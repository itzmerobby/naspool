using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;
using NasPool.Blobs;
using NasPool.Data;
using NasPool.Core;
using NasPool.Devices;

namespace NasPool.WebDav;

/// <summary>The WebDav Server, this is the part that actually acts like the filesystem on windows and linux. This is the only interface exposed to the network.</summary>
public sealed class WebDav(Catalog catalog, DevicePool pool, Storage storage, ILogger<WebDav> logger)
{
    private static readonly XNamespace D = "DAV:";
    private static readonly XNamespace Ms = "urn:schemas-microsoft-com:";
    private static readonly FileExtensionContentTypeProvider Types = new();
    private const string Methods = "OPTIONS, GET, HEAD, PUT, DELETE, MKCOL, COPY, MOVE, PROPFIND, PROPPATCH, LOCK, UNLOCK";

    /// <summary>
    /// Handles a single HTTP request. This maps each requests type to a handling function.
    /// </summary>
    public async Task Handle(HttpContext ctx)
    {
        try
        {
            var path = Normalize(ctx.Request.Path.Value ?? "/");
            switch (ctx.Request.Method)
            {
                case "OPTIONS":
                    await Options(ctx);
                    break;
                case "GET":
                case "HEAD":
                    await Get(ctx, path);
                    break;
                case "PUT":
                    await Put(ctx, path);
                    break;
                case "DELETE":
                    await Delete(ctx, path);
                    break;
                case "MKCOL":
                    await MkCol(ctx, path);
                    break;
                case "MOVE":
                    await Transfer(ctx, path, move: true);
                    break;
                case "COPY":
                    await Transfer(ctx, path, move: false);
                    break;
                case "PROPFIND":
                    await PropFind(ctx, path);
                    break;
                case "PROPPATCH":
                    await PropPatch(ctx, path);
                    break;
                case "LOCK":
                    await Lock(ctx, path);
                    break;
                case "UNLOCK":
                    ctx.Response.StatusCode = 204;
                    break;
                default:
                    ctx.Response.StatusCode = 405;
                    break;
            }
        }
        catch (PoolException e) when (!ctx.Response.HasStarted)
        {
            logger.LogDebug("WebDAV {Method} {Path} rejected: {Status} {Message}",
                ctx.Request.Method, ctx.Request.Path, e.Status, e.Message);
            ctx.Response.StatusCode = e.Status;
            await ctx.Response.WriteAsync(e.Message);
        }
        catch (XmlException) when (!ctx.Response.HasStarted)
        {
            logger.LogWarning("Invalid XML body for {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
            ctx.Response.StatusCode = 400;
        }
        catch (IOException e) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested
                                    && e is not BadHttpRequestException)
        {
            logger.LogError(e, "I/O failure handling {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
            ctx.Response.StatusCode = 507; // Most likely a device filled up or failed mid-write.
        }
    }

    /// <summary>
    /// Automatically normalizes and validates paths.
    /// </summary>
    private static string Normalize(string raw)
    {
        var parts = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or ".." || p.Contains('\0'))) throw new PoolException(400, "Invalid path");
        return "/" + string.Join('/', parts);
    }

    private static Task Options(HttpContext ctx)
    {
        ctx.Response.Headers["DAV"] = "1, 2";
        ctx.Response.Headers["MS-Author-Via"] = "DAV";
        ctx.Response.Headers.Allow = Methods;
        ctx.Response.StatusCode = 200;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Returns a content type based on a file name.
    /// </summary>
    private static string ContentType(string name) =>
        Types.TryGetContentType(name, out var t) ? t : "application/octet-stream";

    /// <summary>
    /// Handles reading a file in WebDav.
    /// </summary>
    private async Task Get(HttpContext ctx, string path)
    {
        // Get the catalog entry for this path.
        var e = catalog.Get(path) ?? throw new PoolException(404, "Not found");

        // Builds an index page.
        if (e.IsDir)
        {
            var html = new StringBuilder("<!doctype html><meta charset=utf-8><ul>");
            foreach (var c in catalog.Children(e.Path))
                html.Append($"<li><a href=\"{Href(c)}\">{WebUtility.HtmlEncode(c.Name)}{(c.IsDir ? "/" : "")}</a>");
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(html.ToString());
            return;
        }

        // Stored files must never run as scripts on this origin.
        ctx.Response.Headers["Content-Security-Policy"] = "sandbox";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        await Results.Stream(storage.OpenRead(e), ContentType(e.Name), lastModified: e.Modified,
            entityTag: new EntityTagHeaderValue($"\"{e.Blob}\""), enableRangeProcessing: true).ExecuteAsync(ctx);
    }

    /// <summary>
    /// Handles writing contents to a file in WebDav.
    /// </summary>
    private async Task Put(HttpContext ctx, string path)
    {
        if (ctx.Request.Headers.ContainsKey("Content-Range")) throw new PoolException(400, "Partial PUT is not supported");

        // macOS sends the size in this header when uploading with chunked encoding.
        var size = ctx.Request.ContentLength
                   ?? (long.TryParse(ctx.Request.Headers["X-Expected-Entity-Length"], out var x) ? x : null);
        var created = await storage.Put(path, ctx.Request.Body, size, ctx.RequestAborted);
        ctx.Response.StatusCode = created ? 201 : 204;
    }

    /// <summary>
    /// Handles deleting a file or a directory in WebDav.
    /// </summary>
    private Task Delete(HttpContext ctx, string path)
    {
        // TODO: Make this operation actually `async`.
        storage.Discard(catalog.Delete(path));
        ctx.Response.StatusCode = 204;
        return Task.CompletedTask;
    }

    private Task MkCol(HttpContext ctx, string path)
    {
        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
            throw new PoolException(415, "MKCOL takes no body");
        catalog.CreateDirectory(path); // TODO: Make this async.
        ctx.Response.StatusCode = 201;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Moves or copies a file or a directory into a different location in WebDav.
    /// </summary>
    private async Task Transfer(HttpContext ctx, string src, bool move)
    {
        var header = ctx.Request.Headers["Destination"].ToString();
        if (!Uri.TryCreate(header, UriKind.RelativeOrAbsolute, out var uri) || header.Length == 0)
            throw new PoolException(400, "Missing Destination header");
        var raw = header.StartsWith('/') ? header.Split('?', '#')[0] : uri.IsAbsoluteUri ? uri.AbsolutePath
            : throw new PoolException(400, "Bad Destination header");
        var dst = Normalize(Uri.UnescapeDataString(raw));
        var overwrite = ctx.Request.Headers["Overwrite"] != "F";

        bool created;
        if (move)
        {
            var (replaced, existed) = catalog.Move(src, dst, overwrite);
            storage.Discard(replaced);
            created = !existed;
        }
        else
        {
            created = await storage.Copy(src, dst, overwrite, ctx.Request.Headers["Depth"] != "0", ctx.RequestAborted);
        }
        ctx.Response.StatusCode = created ? 201 : 204;
    }

    private static string Href(Entry e)
    {
        var p = string.Join('/', e.Path.Split('/').Select(Uri.EscapeDataString));
        return e.IsDir && !p.EndsWith('/') ? p + "/" : p;
    }

    private static XElement LockSupport() => new(D + "supportedlock",
        new XElement(D + "lockentry",
            new XElement(D + "lockscope", new XElement(D + "exclusive")),
            new XElement(D + "locktype", new XElement(D + "write"))));

    private static XElement Response(Entry e, (long Used, long Free)? quota)
    {
        var prop = new XElement(D + "prop",
            new XElement(D + "displayname", e.Name),
            new XElement(D + "resourcetype", e.IsDir ? new XElement(D + "collection") : null),
            new XElement(D + "getlastmodified", e.Modified.ToString("R", CultureInfo.InvariantCulture)),
            new XElement(D + "creationdate", e.Modified.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
            LockSupport());
        if (!e.IsDir)
            prop.Add(new XElement(D + "getcontentlength", e.Size),
                     new XElement(D + "getcontenttype", ContentType(e.Name)),
                     new XElement(D + "getetag", $"\"{e.Blob}\""));
        if (quota is { } q)
            prop.Add(new XElement(D + "quota-used-bytes", q.Used), new XElement(D + "quota-available-bytes", q.Free));

        return new XElement(D + "response",
            new XElement(D + "href", Href(e)),
            new XElement(D + "propstat", prop, new XElement(D + "status", "HTTP/1.1 200 OK")));
    }

    private static async Task Xml(HttpContext ctx, int status, XElement root)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/xml; charset=utf-8";
        await ctx.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + root.ToString(SaveOptions.DisableFormatting));
    }

    private static async Task<XDocument?> Body(HttpContext ctx)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int n;
        while ((n = await ctx.Request.Body.ReadAsync(chunk, ctx.RequestAborted)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > 1 << 20) throw new PoolException(413, "Request too large");
        }
        if (buffer.Length == 0) return null;
        buffer.Position = 0;
        return XDocument.Load(buffer); // DTDs are prohibited by default
    }

    private async Task PropFind(HttpContext ctx, string path)
    {
        await Body(ctx); // validate, then always answer with all properties
        var e = catalog.Get(path) ?? throw new PoolException(404, "Not found");

        (long, long)? quota = null;
        if (e.IsDir)
        {
            var free = pool.Online().Values.Sum(pool.FreeFor);
            quota = (catalog.UsedBytes(), free);
        }

        var list = new XElement(D + "multistatus", new XAttribute(XNamespace.Xmlns + "D", D), Response(e, quota));
        // Depth: infinity is treated as 1 so one request can't walk the whole pool.
        if (e.IsDir && ctx.Request.Headers["Depth"] != "0")
            list.Add(catalog.Children(e.Path).Select(c => Response(c, null)));
        await Xml(ctx, 207, list);
    }

    private async Task PropPatch(HttpContext ctx, string path)
    {
        var e = catalog.Get(path) ?? throw new PoolException(404, "Not found");
        var doc = await Body(ctx) ?? throw new PoolException(400, "Empty body");
        var props = doc.Descendants(D + "prop").Elements().ToList();

        // Windows Explorer sends the original file date this way. Other properties are accepted and not stored.
        var mtime = props.FirstOrDefault(p => p.Name == Ms + "Win32LastModifiedTime");
        if (e.Path != "/" && mtime != null && DateTime.TryParse(mtime.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when))
            catalog.SetModified(e.Path, when);

        await Xml(ctx, 207, new XElement(D + "multistatus",
            new XElement(D + "response",
                new XElement(D + "href", Href(e)),
                new XElement(D + "propstat",
                    new XElement(D + "prop", props.Select(p => new XElement(p.Name))),
                    new XElement(D + "status", "HTTP/1.1 200 OK")))));
    }

    private async Task Lock(HttpContext ctx, string path)
    {
        await Body(ctx);
        var created = false;
        if (catalog.Get(path) == null)
            created = await storage.Put(path, Stream.Null, 0, ctx.RequestAborted);

        var token = "opaquelocktoken:" + new Guid(RandomNumberGenerator.GetBytes(16));
        ctx.Response.Headers["Lock-Token"] = $"<{token}>";
        await Xml(ctx, created ? 201 : 200, new XElement(D + "prop",
            new XElement(D + "lockdiscovery",
                new XElement(D + "activelock",
                    new XElement(D + "locktype", new XElement(D + "write")),
                    new XElement(D + "lockscope", new XElement(D + "exclusive")),
                    new XElement(D + "depth", "0"),
                    new XElement(D + "timeout", "Second-3600"),
                    new XElement(D + "locktoken", new XElement(D + "href", token))))));
    }
}
