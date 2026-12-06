"""Partition the pinned RoFormer transformers without changing their weights or operations.
Run during release builds; only the small transformer parts are downloaded.
"""
import argparse
import hashlib
import json
import pathlib
import re
import shutil
import urllib.request
import urllib.error
import os
from collections import defaultdict

import numpy as np
import onnx
import onnxruntime as ort
from onnx import helper, TensorProto

ROOT = pathlib.Path(__file__).resolve().parents[2]
BASE = os.environ.get("VITE_VOCAL_MODEL_BASE_URL", "https://models.composer.dacubeking.com").rstrip("/") + "/mel-band-roformer/"
MAX_LIVE = 160 * 1024 * 1024
TARGET_NODES = 65
MIN_NODES = 12

def bytes_of(info):
    if info is None or not info.type.HasField("tensor_type"):
        return None
    t = info.type.tensor_type
    widths = {TensorProto.FLOAT: 4, TensorProto.FLOAT16: 2, TensorProto.INT64: 8,
              TensorProto.INT32: 4, TensorProto.BOOL: 1, TensorProto.DOUBLE: 8,
              TensorProto.UINT8: 1, TensorProto.INT8: 1}
    if t.elem_type not in widths or not t.HasField("shape"):
        return None
    size = widths[t.elem_type]
    for dim in t.shape.dim:
        if not dim.HasField("dim_value") or dim.dim_value < 0:
            return None
        size *= dim.dim_value
    return size

def split(model):
    inferred = onnx.shape_inference.infer_shapes(model, strict_mode=False, data_prop=True)
    g = inferred.graph
    if g.sparse_initializer or any(a.type in (onnx.AttributeProto.GRAPH, onnx.AttributeProto.GRAPHS)
                                   for n in g.node for a in n.attribute):
        raise ValueError("Unsupported nested or sparse graph")
    nodes = list(g.node)
    info = {v.name: v for v in [*g.input, *g.output, *g.value_info]}
    init = {v.name: v for v in g.initializer}
    outputs = [v.name for v in g.output]
    uses = defaultdict(list)
    produced = {}
    for i, node in enumerate(nodes):
        for name in node.input:
            if name: uses[name].append(i)
        for name in node.output:
            if name: produced[name] = i
    for name in outputs: uses[name].append(len(nodes))

    def live_at(cut):
        return [name for name, i in produced.items() if i < cut and
                any(j >= cut for j in uses[name])]

    def cost(cut):
        sizes = [bytes_of(info.get(n)) for n in live_at(cut)]
        if any(s is None for s in sizes): return None
        total = sum(sizes)
        return total if total <= MAX_LIVE else None

    cuts = [0]
    while len(nodes) - cuts[-1] > TARGET_NODES + MIN_NODES:
        lo = cuts[-1] + MIN_NODES
        hi = min(cuts[-1] + TARGET_NODES * 2, len(nodes) - MIN_NODES)
        candidates = []
        for cut in range(lo, hi + 1):
            size = cost(cut)
            if size is None: continue
            # Prefer relatively small boundaries and cuts near the target size.
            # Never cut through a large live attention score tensor if a smaller
            # boundary is available.
            score = size / (16 * 1024 * 1024) + abs(cut - cuts[-1] - TARGET_NODES) / 16
            candidates.append((score, cut))
        if not candidates: break
        cuts.append(min(candidates)[1])
    cuts.append(len(nodes))
    # A short graph can still benefit from a boundary near its midpoint.
    if len(cuts) == 2:
        choices = [(cost(i), i) for i in range(MIN_NODES, len(nodes) - MIN_NODES + 1)
                   if cost(i) is not None]
        if choices:
            cuts.insert(1, min(choices, key=lambda c: c[0] / (16 * 1024 * 1024) + abs(c[1] - len(nodes)/2)/16)[1])
    parts = []
    for start, end in zip(cuts, cuts[1:]):
        seg = nodes[start:end]
        local = {v for n in seg for v in n.output if v}
        ins = list(dict.fromkeys(v for n in seg for v in n.input if v and v not in local and v not in init))
        weights = list(dict.fromkeys(v for n in seg for v in n.input if v in init))
        outs = [v for n in seg for v in n.output if v and any(j >= end for j in uses[v])]
        if not outs or any(v not in info for v in ins + outs):
            raise ValueError("Missing typed graph boundary")
        graph = helper.make_graph(seg, f"{g.name}_{start}_{end}", [info[v] for v in ins],
                                  [info[v] for v in outs], [init[v] for v in weights])
        part = onnx.ModelProto()
        part.CopyFrom(inferred)
        part.graph.CopyFrom(graph)
        onnx.checker.check_model(part)
        parts.append(part)
    # Each original node must occur exactly once; no operation or initializer is rewritten.
    assert sum(len(p.graph.node) for p in parts) == len(nodes)
    return parts

def verify(original, parts):
    opts = ort.SessionOptions()
    opts.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_BASIC
    opts.enable_cpu_mem_arena = False
    opts.intra_op_num_threads = 2
    session = ort.InferenceSession(original.SerializeToString(), opts, providers=["CPUExecutionProvider"])
    rng = np.random.default_rng(42)
    values = {}
    for i in session.get_inputs():
        assert all(isinstance(d, int) and d > 0 for d in i.shape), i.shape
        dtype = {"tensor(float)": np.float32, "tensor(float16)": np.float16}[i.type]
        values[i.name] = (rng.standard_normal(i.shape) * .1).astype(dtype)
    names = [o.name for o in session.get_outputs()]
    expected = session.run(names, values)
    del session
    for part in parts:
        session = ort.InferenceSession(part.SerializeToString(), opts, providers=["CPUExecutionProvider"])
        names2 = [o.name for o in session.get_outputs()]
        result = session.run(names2, {i.name: values[i.name] for i in session.get_inputs()})
        values.update(zip(names2, result))
        del session
    for name, baseline in zip(names, expected):
        actual = values[name]
        assert np.isfinite(actual).all() and np.isfinite(baseline).all(), "Nonfinite output"
        np.testing.assert_allclose(actual.astype(np.float32), baseline.astype(np.float32), rtol=.015, atol=.004)
    print("Graph 7 CPU numerical equivalence check passed", flush=True)

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=pathlib.Path, required=True)
    parser.add_argument("--input", type=pathlib.Path, help="Directory containing authorized copies of the pinned ONNX files")
    args = parser.parse_args()
    pins = (ROOT / "src/audio/separation/roformer/model-parts.ts").read_text(encoding="utf-8")
    files = re.findall(r'name: "([^"]+)",\s*bytes: (\d+),\s*sha256: "([a-f0-9]{64})"', pins)
    assert len(files) == 14, "Unexpected RoFormer pin count"
    out = args.output
    if out.exists(): shutil.rmtree(out)
    out.mkdir(parents=True)
    manifest = {}
    for idx in [6, *range(1, 6), *range(7, 13)]:
        name, size, digest = files[idx]
        if args.input is not None:
            data = (args.input / name).read_bytes()
        else:
            request = urllib.request.Request(BASE + name, headers={"User-Agent": "BetterLyricsComposerDesktop-Build/1.0", "Accept": "application/octet-stream"})
            with urllib.request.urlopen(request, timeout=45) as response:
                data = response.read(int(size) + 1)
        if len(data) != int(size) or hashlib.sha256(data).hexdigest() != digest:
            raise ValueError(f"Model pin mismatch: {name}")
        original = onnx.load_model_from_string(data)
        try:
            parts = split(original)
            if len(parts) < 2: raise ValueError("No safe partition boundary")
            if [v.name for v in parts[0].graph.input] != [v.name for v in original.graph.input]:
                raise ValueError("First partition must retain original input interface")
            if [v.name for v in parts[-1].graph.output] != [v.name for v in original.graph.output]:
                raise ValueError("Final partition must retain original output interface")
            if idx == 6: verify(original, parts)
        except Exception as error:
            if idx == 6: raise
            print(f"{name}: keeping original (partition unavailable: {error})", flush=True)
            continue
        names = []
        for i, part in enumerate(parts):
            filename = f"part{idx:02d}-{i:02d}.onnx"
            onnx.save_model(part, out / filename)
            names.append(filename)
        manifest[digest] = {"files": names, "outputs": [v.name for v in original.graph.output],
                            "inputs": [[v.name for v in part.graph.input] for part in parts]}
        print(f"{name}: {len(parts)} fused partitions", flush=True)
    assert files[6][2] in manifest, "The failing graph must be partitioned"
    (out / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")

if __name__ == "__main__":
    main()
