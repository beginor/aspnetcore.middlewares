using System;
using System.Buffers;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace Beginor.AspNetCore.Middlewares.GzipStatic;

public class GzipStaticMiddleware {

    private readonly RequestDelegate next;
    private readonly IWebHostEnvironment env;
    private readonly IContentTypeProvider contentTypeProvider;
    private readonly ILogger<GzipStaticMiddleware> logger;

    public GzipStaticMiddleware(
        RequestDelegate next,
        IWebHostEnvironment env,
        IContentTypeProvider contentTypeProvider,
        ILogger<GzipStaticMiddleware> logger
    ) {
        this.next = next ?? throw new ArgumentNullException(nameof(next));
        this.env = env ?? throw new ArgumentNullException(nameof(env));
        this.contentTypeProvider = contentTypeProvider ?? throw new ArgumentNullException(nameof(contentTypeProvider));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task InvokeAsync(HttpContext context) {
        var req = context.Request;
        var reqPath = req.Path.ToString();
        if (string.IsNullOrEmpty(reqPath) || string.IsNullOrEmpty(GetExtension(reqPath))) {
            await next(context);
            return;
        }
        var fileProvider = context.RequestServices.GetService<IFileProvider>()
            ?? env.WebRootFileProvider;
        var fileInfo = fileProvider.GetFileInfo(reqPath);
        if (fileInfo.IsDirectory) {
            await next(context);
            return;
        }
        var zipFileInfo = fileProvider.GetFileInfo(reqPath + ".gz");
        if (!zipFileInfo.Exists) {
            await next(context);
            return;
        }
        if (!AcceptsGzip(req)) {
            await next(context);
            return;
        }
        logger.LogInformation("Handle request for {FilePath} with {GzipFilePath}", fileInfo.PhysicalPath, zipFileInfo.PhysicalPath);
        var etag = "\"" + zipFileInfo.LastModified.UtcDateTime.ToFileTimeUtc().ToString("X") + "\"";
        var res = context.Response;
        res.Headers.Append("Vary", "Accept-Encoding");
        // check for etag;
        if (IsEtagMatched(req.Headers.IfNoneMatch.ToString(), etag)) {
            logger.LogInformation("ETag match, return 304.");
            res.StatusCode = StatusCodes.Status304NotModified;
            res.Headers.ETag = etag;
            await res.CompleteAsync();
            return;
        }
        res.StatusCode = StatusCodes.Status200OK;
        res.Headers.ContentLength = zipFileInfo.Length;
        res.Headers.CacheControl = "no-cache";
        res.Headers.ETag = etag;
        res.ContentType = "application/octet-stream";
        if (contentTypeProvider.TryGetContentType(reqPath, out var contentType)) {
            res.ContentType = contentType;
        }
        res.Headers.ContentEncoding = "gzip";
        await using var stream = zipFileInfo.CreateReadStream();
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try {
            int readed;
            while ((readed = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0) {
                await res.Body.WriteAsync(buffer, 0, readed);
            }
        }
        finally {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        await res.CompleteAsync();
        logger.LogInformation("Return 200 with gzip encoding.");
    }

    private static bool AcceptsGzip(HttpRequest req) {
        var encodings = req.GetTypedHeaders().AcceptEncoding;
        // An explicit "gzip" entry takes precedence over the wildcard "*".
        var gzip = encodings.FirstOrDefault(e => e.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase));
        if (gzip != null) {
            return (gzip.Quality ?? 1.0) > 0;
        }
        var wildcard = encodings.FirstOrDefault(e => e.Value.Equals("*", StringComparison.OrdinalIgnoreCase));
        return wildcard != null && (wildcard.Quality ?? 1.0) > 0;
    }

    private static bool IsEtagMatched(string ifNoneMatch, string etag) {
        if (string.IsNullOrWhiteSpace(ifNoneMatch)) {
            return false;
        }
        foreach (var item in ifNoneMatch.Split(',')) {
            var tag = item.Trim();
            if (tag == "*") {
                return true;
            }
            if (tag.StartsWith("W/", StringComparison.OrdinalIgnoreCase)) {
                tag = tag.Substring(2);
            }
            if (tag.Equals(etag, StringComparison.Ordinal)) {
                return true;
            }
        }
        return false;
    }

    private static string GetExtension(string path) {
        // Don't use Path.GetExtension as that may throw an exception if there are
        // invalid characters in the path. Invalid characters should be handled
        // by the FileProviders
        if (string.IsNullOrWhiteSpace(path)) {
            return String.Empty;
        }
        int index = path.LastIndexOf('.');
        if (index < 0) {
            return string.Empty;
        }
        return path.Substring(index);
    }

}
