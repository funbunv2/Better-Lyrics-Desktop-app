use std::f64::consts::PI;
use std::panic::{catch_unwind, AssertUnwindSafe};

const MAX_BYTES: usize = 16 * 1024 * 1024;
const NEG: f64 = -1e30;

fn word(bytes: &[u8], i: usize) -> Option<usize> {
    Some(u32::from_le_bytes(bytes.get(i*4..i*4+4)?.try_into().ok()?) as usize)
}
fn floats(bytes: &[u8]) -> Option<Vec<f32>> {
    if bytes.len() % 4 != 0 { return None; }
    Some(bytes.chunks_exact(4).map(|b| f32::from_le_bytes(b.try_into().unwrap())).collect())
}
fn float_bytes(a: &[f32], b: &[f32]) -> Vec<u8> {
    let mut out = Vec::with_capacity((a.len()+b.len())*4);
    for &v in a.iter().chain(b) { out.extend_from_slice(&v.to_le_bytes()); }
    out
}
struct Plan { n: usize, reverse: Vec<usize>, twiddle: Vec<(f64,f64)>, window: Vec<f32> }
impl Plan {
    fn new(n: usize) -> Option<Self> {
        if !(2..=8192).contains(&n) || !n.is_power_of_two() { return None; }
        let bits = n.trailing_zeros();
        Some(Self {
            n,
            reverse: (0..n).map(|i| i.reverse_bits() >> (usize::BITS-bits)).collect(),
            twiddle: (0..n/2).map(|k| { let a = -2.0*PI*k as f64/n as f64; (a.cos(),a.sin()) }).collect(),
            window: (0..n).map(|i| (0.5*(1.0-(2.0*PI*i as f64/n as f64).cos())) as f32).collect(),
        })
    }
    fn fft(&self, re: &mut [f32], im: &mut [f32], inverse: bool) {
        if inverse { for v in im.iter_mut() { *v = -*v; } }
        for i in 0..self.n { let j = self.reverse[i]; if j>i { re.swap(i,j); im.swap(i,j); } }
        let mut size=2;
        while size<=self.n {
            let half=size/2; let step=self.n/size;
            for i in (0..self.n).step_by(size) {
                for k in 0..half {
                    let (wr,wi)=self.twiddle[k*step]; let a=i+k; let b=a+half;
                    let (ar,ai,br,bi)=(re[a] as f64,im[a] as f64,re[b] as f64,im[b] as f64);
                    let tr=wr*br-wi*bi; let ti=wr*bi+wi*br;
                    re[b]=(ar-tr) as f32; im[b]=(ai-ti) as f32;
                    re[a]=(ar+tr) as f32; im[a]=(ai+ti) as f32;
                }
            }
            size*=2;
        }
        if inverse { for i in 0..self.n { re[i]=(re[i] as f64/self.n as f64) as f32; im[i]=(-im[i] as f64/self.n as f64) as f32; } }
    }
}
fn stft(n:usize, hop:usize, samples:&[f32], flags:usize) -> Option<Vec<u8>> {
    let plan=Plan::new(n)?;
    if hop==0 || samples.is_empty() || flags>3 { return None; }
    let center=flags&1!=0;
    let frames=if center { 1+samples.len()/hop } else { 1+samples.len().checked_sub(n)?/hop };
    let bins=n/2+1; let count=frames.checked_mul(bins)?;
    if count.checked_mul(8)?>MAX_BYTES { return None; }
    let mut out_re=vec![0.0;count]; let mut out_im=vec![0.0;count];
    let mut re=vec![0.0;n]; let mut im=vec![0.0;n];
    let scale=if flags&2!=0 { 1.0/(n as f64).sqrt() } else { 1.0 };
    let len=samples.len() as isize;
    for f in 0..frames {
        let start=(f*hop) as isize-if center { n as isize/2 } else { 0 };
        for i in 0..n {
            let at=start+i as isize;
            let reflected=if at<0 { (-at).min(len-1) } else if at>=len { (2*len-2-at).max(0) } else { at };
            re[i]=(samples[reflected as usize] as f64*plan.window[i] as f64) as f32;
        }
        im.fill(0.0); plan.fft(&mut re,&mut im,false);
        for b in 0..bins { out_re[f*bins+b]=(re[b] as f64*scale) as f32; out_im[f*bins+b]=(im[b] as f64*scale) as f32; }
    }
    Some(float_bytes(&out_re,&out_im))
}
fn istft(n:usize,hop:usize,len:usize,flags:usize,data:&[f32]) -> Option<Vec<u8>> {
    let plan=Plan::new(n)?;
    let bins=n/2+1;
    if hop==0 || flags>1 || data.len()%(2*bins)!=0 || len.checked_mul(4)?>MAX_BYTES { return None; }
    let count=data.len()/2; let frames=count/bins;
    let padded=len.checked_add(n)?;
    if frames>0 && (frames-1).checked_mul(hop)?.checked_add(n)?>padded { return None; }
    let mut out=vec![0f32;padded]; let mut norm=vec![0f32;padded];
    let mut re=vec![0.0;n]; let mut im=vec![0.0;n];
    let scale=if flags==1 { (n as f64).sqrt() } else { 1.0 };
    for f in 0..frames {
        re[..bins].copy_from_slice(&data[f*bins..(f+1)*bins]);
        im[..bins].copy_from_slice(&data[count+f*bins..count+(f+1)*bins]);
        for b in 1..bins-1 { re[n-b]=re[b]; im[n-b]=-im[b]; }
        plan.fft(&mut re,&mut im,true);
        for i in 0..n {
            let j=f*hop+i; let w=plan.window[i] as f64;
            out[j]=(out[j] as f64+re[i] as f64*scale*w) as f32;
            norm[j]=(norm[j] as f64+w*w) as f32;
        }
    }
    let mut result=vec![0.0;len];
    for i in 0..len { let j=i+n/2; if norm[j]>1e-8 { result[i]=(out[j] as f64/norm[j] as f64) as f32; } }
    Some(float_bytes(&result,&[]))
}
fn ctc(frames:usize, classes:usize, probs:&[f32], tokens:&[usize]) -> Option<Vec<u8>> {
    if frames==0 || classes<2 || tokens.is_empty() || probs.len()!=frames.checked_mul(classes)? ||
        tokens.iter().any(|&t| t==0 || t>=classes) { return None; }
    let states=tokens.len().checked_mul(2)?.checked_add(1)?;
    let cells=frames.checked_mul(states)?;
    if cells>64_000_000 || tokens.len().checked_mul(16)?>MAX_BYTES { return None; }
    let mut ext=vec![0;states]; let mut skip=vec![false;states];
    for (k,&token) in tokens.iter().enumerate() { ext[2*k+1]=token; skip[2*k+1]=k>0 && token!=tokens[k-1]; }
    let mut back=vec![0u8;(cells+3)/4]; let mut score=vec![NEG;states];
    score[0]=probs[0] as f64; score[1]=probs[ext[1]] as f64;
    for t in 1..frames {
        for s in (0..=(states-1).min(2*t+1)).rev() {
            let mut best=score[s]; let mut arg=0u8;
            if s>0 && score[s-1]>best { best=score[s-1]; arg=1; }
            if skip[s] && score[s-2]>best { best=score[s-2]; arg=2; }
            score[s]=best+probs[t*classes+ext[s]] as f64;
            let i=t*states+s; back[i/4]|=arg<<((i%4)*2);
        }
    }
    let mut s=if score[states-1]>=score[states-2] { states-1 } else { states-2 };
    if score[s]<=NEG/2.0 || !score[s].is_finite() { return Some(Vec::new()); }
    let mut first=vec![-1i32;tokens.len()]; let mut last=vec![0i32;tokens.len()]; let mut sum=vec![0f64;tokens.len()];
    for t in (0..frames).rev() {
        if s%2==1 { let k=(s-1)/2; if first[k]<0 { last[k]=t as i32; } first[k]=t as i32; sum[k]+=probs[t*classes+ext[s]] as f64; }
        let i=t*states+s; s=s.checked_sub(((back[i/4]>>((i%4)*2))&3) as usize)?;
    }
    if first.iter().any(|&f| f<0) { return Some(Vec::new()); }
    let mut out=Vec::with_capacity(tokens.len()*16);
    for k in 0..tokens.len() { out.extend_from_slice(&first[k].to_le_bytes()); out.extend_from_slice(&last[k].to_le_bytes()); out.extend_from_slice(&sum[k].to_le_bytes()); }
    Some(out)
}
fn run(input:&[u8]) -> Option<Vec<u8>> {
    let op=word(input,0)?; let a=word(input,1)?; let b=word(input,2)?; let c=word(input,3)?; let d=word(input,4)?;
    let payload=input.get(20..)?;
    match op {
        1 if payload.len()==c.checked_mul(4)? => stft(a,b,&floats(payload)?,d),
        2 => istft(a,b,c,d,&floats(payload)?),
        3 if d==0 => {
            let p=a.checked_mul(b)?.checked_mul(4)?;
            if payload.len()!=p.checked_add(c.checked_mul(4)?)? { return None; }
            let tokens: Vec<usize>=payload[p..].chunks_exact(4).map(|v| u32::from_le_bytes(v.try_into().unwrap()) as usize).collect();
            ctc(a,b,&floats(&payload[..p])?,&tokens)
        }
        _=>None,
    }
}
// Returns bytes written, 0 for no CTC path, -1 on unsupported/invalid input.
// Buffers are caller-owned and never retained. The managed caller supplies disjoint buffers.
#[no_mangle]
pub unsafe extern "C" fn composer_process(input:*const u8, input_len:usize, output:*mut u8, output_cap:usize)->isize {
    if input.is_null() || output.is_null() || !(20..=MAX_BYTES).contains(&input_len) || output_cap>MAX_BYTES { return -1; }
    catch_unwind(AssertUnwindSafe(|| {
        let bytes=unsafe { std::slice::from_raw_parts(input,input_len) };
        match run(bytes) {
            Some(result) if result.len()<=output_cap => { unsafe { std::ptr::copy_nonoverlapping(result.as_ptr(),output,result.len()); } result.len() as isize },
            _=>-1,
        }
    })).unwrap_or(-1)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test] fn round_trip() {
        let samples:Vec<f32>=(0..64).map(|x| (x as f32*0.23).sin()).collect();
        let spec=stft(16,4,&samples,1).unwrap();
        let recovered=floats(&istft(16,4,samples.len(),0,&floats(&spec).unwrap()).unwrap()).unwrap();
        for (a,b) in samples.iter().zip(recovered) { assert!((a-b).abs()<1e-5); }
    }
    #[test] fn ctc_path() {
        let p=[-10.,0.,-10., 0.,-10.,-10., -10.,-10.,0.];
        let out=ctc(3,3,&p,&[1,2]).unwrap();
        assert_eq!(word(&out,0),Some(0)); assert_eq!(word(&out,4),Some(2));
        assert!(ctc(1,2,&[-10.,0.],&[1,1]).unwrap().is_empty());
    }
    #[test] fn rejects_invalid_input() { assert!(run(&[0;20]).is_none()); assert!(stft(3,1,&[0.],1).is_none()); }
}
