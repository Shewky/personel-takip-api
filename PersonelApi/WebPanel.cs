using System.Reflection;

static class WebPanel
{
    private static readonly Dictionary<string, string> Assets = new(StringComparer.Ordinal)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["style.css"] = "text/css; charset=utf-8",
        ["qrcode.js"] = "text/javascript; charset=utf-8"
    };

    public static void Map(WebApplication app)
    {
        app.MapGet("/", (HttpContext context) => Serve(context, "index.html"));
        var apk = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "Apk", "PersonelTakip.apk"));
        app.MapMethods("/apk", [HttpMethods.Get, HttpMethods.Head], (HttpContext context) =>
        {
            if (!File.Exists(apk))
                return Results.Text("Android APK dosyası henüz yüklenmedi.", statusCode: StatusCodes.Status404NotFound);
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.File(apk, "application/vnd.android.package-archive", "PersonelTakip.apk",
                enableRangeProcessing: true);
        });
        app.MapGet("/panel", (HttpContext context) => Results.Redirect(context.Request.PathBase + "/" + context.Request.QueryString));
        app.MapGet("/panel-assets/{asset}", (HttpContext context, string asset) =>
            asset == "index.html" ? Results.NotFound() : Serve(context, asset));
    }

    private static IResult Serve(HttpContext context, string name)
    {
        if (!Assets.TryGetValue(name, out var contentType)) return Results.NotFound();
        var content = Assembly.GetExecutingAssembly().GetManifestResourceStream("PersonelApi.Web." + name);
        if (content is null) return Results.NotFound();
        context.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' blob: data:; media-src 'self' blob:; " +
            "connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        return Results.Stream(content, contentType);
    }
}
