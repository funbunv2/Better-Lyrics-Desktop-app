using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Http;

namespace Composer.Desktop;

internal static class NativeProcessing
{
    private const int Limit = 16 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(2, 2);

    [DllImport("composer_native", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern nint composer_process([In] byte[] input, nuint inputLen,
        [Out] byte[] output, nuint outputCap);

    public static async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        if (request.Host.Host != "localhost" || request.Headers["Sec-Fetch-Site"] != "same-origin" ||
            request.Headers["X-Composer-Native"] != "1" || request.ContentType != "application/octet-stream" ||
            request.ContentLength is not long length || length < 20 || length > Limit)
        {
            response.StatusCode = 403;
            return;
        }
        if (!await Slots.WaitAsync(0, context.RequestAborted))
        {
            response.StatusCode = 503;
            return;
        }
        try
        {
            var input = new byte[(int)length];
            await request.Body.ReadExactlyAsync(input, context.RequestAborted);
            int capacity = OutputCapacity(input);
            if (capacity <= 0 || capacity > Limit) { response.StatusCode = 400; return; }
            var output = new byte[capacity];
            nint count;
            try { count = composer_process(input, (nuint)input.Length, output, (nuint)output.Length); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            { response.StatusCode = 503; return; }
            if (count < 0 || count > capacity) { response.StatusCode = 400; return; }
            if (count == 0) { response.StatusCode = 204; return; }
            response.ContentType = "application/octet-stream";
            response.Headers.CacheControl = "no-store";
            response.ContentLength = (int)count;
            await response.Body.WriteAsync(output.AsMemory(0, (int)count), context.RequestAborted);
        }
        finally { Slots.Release(); }
    }

    private static int OutputCapacity(byte[] input)
    {
        long op = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(0,4));
        long a = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(4,4));
        long b = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(8,4));
        long c = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(12,4));
        long d = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(16,4));
        long bytes = 0;
        if (op == 1 && a >= 2 && a <= 8192 && b > 0 && c > 0 && d <= 3 && c * 4 == input.Length - 20)
        {
            long framed = (d & 1) != 0 ? c : c - a;
            if (framed >= 0) bytes = (1 + framed / b) * (a / 2 + 1) * 8;
        }
        else if (op == 2 && a >= 2 && a <= 8192 && b > 0 && d <= 1) bytes = c * 4;
        else if (op == 3 && a > 0 && b > 0 && c > 0 && d == 0) bytes = c * 16;
        return bytes > 0 && bytes <= Limit ? (int)bytes : 0;
    }
}
