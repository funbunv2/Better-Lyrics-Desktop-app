using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace Composer.Desktop;

internal sealed class LocalWebContent(string directory)
{
    private const int Port = 4173;
    public static readonly Uri EditorUri = new($"http://localhost:{Port}/");
    private static readonly Uri PreviewUri = new($"http://127.0.0.1:{Port}/");

    public static bool IsEditor(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == EditorUri.Scheme && uri.Host == EditorUri.Host
        && uri.Port == Port && uri.UserInfo.Length == 0;

    public async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = directory, Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.ListenLocalhost(Port);
        });

        var server = builder.Build();
        server.Use(async (context, next) =>
        {
            var host = context.Request.Host;
            if (host.Port != Port || (host.Host != EditorUri.Host && host.Host != PreviewUri.Host))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            // Match Vite SSG's flat HTML output for clean routes, including the isolated preview.
            var path = context.Request.Path.Value?.Trim('/') ?? "";
            if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                && IsSafeRoute(path) && !Path.HasExtension(path))
            {
                var page = path.Length > 0 && File.Exists(Path.Combine(directory, path + ".html"))
                    ? $"/{path}.html"
                    : "/index.html";
                context.Request.Path = page;
            }
            await next(context);
        });

        server.MapPost("/__desktop/native-processing.bin", NativeProcessing.HandleAsync);

        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".mjs"] = "text/javascript";
        contentTypes.Mappings[".wasm"] = "application/wasm";
        contentTypes.Mappings[".onnx"] = "application/octet-stream";
        server.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(directory),
            ContentTypeProvider = contentTypes,
            OnPrepareResponse = context =>
            {
                if (context.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    context.Context.Response.Headers.CacheControl = "no-cache";
            },
        });

        try
        {
            await server.StartAsync();
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    private static bool IsSafeRoute(string path) =>
        path.All(character => char.IsAsciiLetterOrDigit(character) || character is '/' or '-' or '_');
}
