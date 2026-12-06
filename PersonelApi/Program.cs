using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();
builder.Services.AddWindowsService(options => options.ServiceName = "PersonelApi");
builder.Services.AddSingleton<SqlStore>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 12, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy("scan", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 90, Window = TimeSpan.FromMinutes(1) }));
});

using var certificate = LoadCertificate(builder.Configuration["certificate-thumbprint"]);
var port = builder.Configuration.GetValue("port", certificate is null ? 5088 : 8443);
if (port is < 1 or > 65535) throw new InvalidOperationException("Geçerli bir API portu girin.");
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 16 * 1024;
    options.Listen(certificate is null ? IPAddress.Loopback : IPAddress.Any, port, endpoint =>
    {
        if (certificate is not null) endpoint.UseHttps(certificate);
    });
});

var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    try { await next(); }
    catch (ApiFailure error)
    {
        await Results.Json(new { error = error.Message }, statusCode: error.Status).ExecuteAsync(context);
    }
    catch (SqlException error) when (error.Number is >= 51111 and <= 51123)
    {
        var status = error.Number == 51120 ? 403 : 409;
        await Results.Json(new { error = error.Message }, statusCode: status).ExecuteAsync(context);
    }
    catch (SqlException error) when (error.Number is 2601 or 2627)
    {
        await Results.Conflict(new { error = "Bu kayıt zaten mevcut." }).ExecuteAsync(context);
    }
    catch (Exception error) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        if (error is SqlException sql)
            app.Logger.LogError("API SQL isteği işlenemedi. Yol: {Path}, SQL hata numarası: {Number}, durum: {State}.",
                context.Request.Path, sql.Number, sql.State);
        else
            app.Logger.LogError("API isteği işlenemedi ({ExceptionType}).", error.GetType().Name);
        await Results.Json(new { error = "İşlem tamamlanamadı. SQL bağlantısını ve hizmet kayıtlarını kontrol edin." },
            statusCode: 503).ExecuteAsync(context);
    }
});
app.UseRateLimiter();
WebPanel.Map(app);

app.MapGet("/health", async (SqlStore store, CancellationToken ct) =>
{
    var ready = await store.Ready(ct);
    return Results.Json(new { status = ready ? "ready" : "schema-missing" }, statusCode: ready ? 200 : 503);
});

var v1 = app.MapGroup("/v1");
v1.MapPost("/login", async (LoginRequest input, SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    var name = Input.Required(input.Username, 80, "Kullanıcı adı");
    var password = Input.Required(input.Password, 150, "Parola", trim: false);
    var user = await store.User(name, ct);
    var valid = Credentials.Verify(password, user?.PasswordHash);
    if (user is null || !valid || !user.Active) throw new ApiFailure(401, "Kullanıcı adı veya parola hatalı.");
    var session = sessions.Create(user);
    return Results.Ok(new { token = session.Token, expiresUtc = session.Expiry, user.Role,
        user.EmployeeId, passwordChangeRequired = user.MustChange,
        canScan = user.CanScan, canManageAdmins = user.IsPrimaryAdmin, canWork = user.CanWork });
}).RequireRateLimiting("login");

v1.MapPost("/presence", async (HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    await Auth.User(context, store, sessions, ct, allowPasswordChange: true);
    sessions.MarkPresent(Input.Bearer(context));
    return Results.NoContent();
});

v1.MapPost("/logout", (HttpContext context, SessionStore sessions) =>
{
    sessions.Remove(Input.Bearer(context));
    return Results.NoContent();
});

v1.MapPost("/password", async (HttpContext context, PasswordRequest input, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var user = await Auth.User(context, store, sessions, ct, allowPasswordChange: true);
    if (!Credentials.Verify(Input.Required(input.CurrentPassword, 150, "Mevcut parola", false), user.PasswordHash))
        throw new ApiFailure(400, "Mevcut parola hatalı.");
    var password = Input.NewPassword(input.NewPassword);
    if (input.ConfirmPassword is not null && !string.Equals(password, input.ConfirmPassword, StringComparison.Ordinal))
        throw new ApiFailure(400, "Yeni parolalar eşleşmiyor.");
    if (string.Equals(password, input.CurrentPassword, StringComparison.Ordinal))
        throw new ApiFailure(400, "Yeni parola mevcut paroladan farklı olmalıdır.");
    await store.ChangePassword(user, Credentials.Hash(password), ct);
    sessions.RemoveFor(user.Id);
    return Results.NoContent();
});

v1.MapGet("/work-status", async (HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    var user = await Auth.User(context, store, sessions, ct);
    if (!user.CanWork || user.EmployeeId is not int employeeId)
        throw new ApiFailure(403, "Mesai durumu personel hesabına aittir.");
    return Results.Ok(await store.WorkStatus(employeeId, ct));
});

v1.MapPost("/qr", async (HttpContext context, QrRequest input, SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    var user = await Auth.User(context, store, sessions, ct);
    if (!user.CanWork || user.EmployeeId is not int employeeId)
        throw new ApiFailure(403, "QR kodu personel hesabından oluşturulur.");
    var operation = Input.Required(input.Operation, 15, "İşlem").ToUpperInvariant();
    if (operation is not ("GIRIS" or "CIKIS" or "MOLA_BASLAT" or "MOLA_BITIR"))
        throw new ApiFailure(400, "İşlem türü geçersiz.");
    var token = Credentials.NewToken();
    var end = await store.IssueQr(employeeId, operation, Credentials.Digest(token), ct);
    return Results.Ok(new { qr = "PT1:" + token, expiresUtc = end, validForSeconds = 60 });
});

v1.MapPost("/scan", async (HttpContext context, ScanRequest input, SqlStore store, CancellationToken ct) =>
{
    var device = Input.Bearer(context);
    if (!Credentials.IsToken(device)) throw new ApiFailure(401, "Tablet anahtarı geçersiz.");
    return Results.Ok(await store.Scan(Credentials.Digest(device), ScanCode(input), ct));
}).RequireRateLimiting("scan");

v1.MapPost("/admin/scan", async (HttpContext context, ScanRequest input, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var user = await Auth.Admin(context, store, sessions, ct);
    if (!user.CanScan) throw new ApiFailure(403, "Bu yönetici hesabında okutma yetkisi kapalı.");
    return Results.Ok(await store.Scan(Credentials.AdminScannerDigest(user.Id), ScanCode(input), ct));
}).RequireRateLimiting("scan");

v1.MapGet("/admin/scanner-status", async (HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    var user = await Auth.Admin(context, store, sessions, ct);
    return Results.Ok(new { canScan = user.CanScan, canManageAdmins = user.IsPrimaryAdmin, canWork = user.CanWork });
});

v1.MapGet("/admin/scanners", async (HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    await PrimaryAdmin(context, store, sessions, ct);
    return Results.Ok(await store.AdminScanners(ct));
});

v1.MapPut("/admin/scanners/{id:int}", async (HttpContext context, int id, ScannerPermission input,
    SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    await PrimaryAdmin(context, store, sessions, ct);
    if (!await store.SetAdminScanner(id, input.Enabled, ct)) throw new ApiFailure(404, "Yönetici hesabı bulunamadı.");
    return Results.NoContent();
});

v1.MapGet("/report", async (HttpContext context, int? employeeId, DateOnly? date,
    SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    var user = await Auth.User(context, store, sessions, ct);
    if (user.Role == "PERSONEL" && employeeId.HasValue && employeeId != user.EmployeeId)
        throw new ApiFailure(403, "Bu personelin raporuna erişemezsiniz.");
    var target = user.Role == "ADMIN" ? employeeId ?? user.EmployeeId : user.EmployeeId;
    if (target is null or <= 0) throw new ApiFailure(400, "Personel seçin.");
    return Results.Ok(await store.Report(target.Value, date ?? ReportPeriods.Today, ct));
});

v1.MapGet("/admin/employees", async (HttpContext context, bool? includeInactive, SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    await Auth.Admin(context, store, sessions, ct);
    return Results.Ok(await store.Employees(includeInactive == true, sessions.OnlineUsers(), ct));
});

v1.MapPut("/admin/employees/{id:int}/password", async (HttpContext context, int id, AdminPassword input, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var actor = await Auth.Admin(context, store, sessions, ct);
    var target = await store.ManageEmployee(actor, id, null, Credentials.Hash(Input.NewPassword(input.Password)), ct);
    if (target.HasValue) sessions.RemoveFor(target.Value);
    return Results.NoContent();
});

v1.MapPut("/admin/employees/{id:int}/active", async (HttpContext context, int id, EmployeeActive input, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var actor = await Auth.Admin(context, store, sessions, ct);
    if (input.Active is not bool enabled) throw new ApiFailure(400, "Personel durumu belirtilmeli.");
    var target = await store.ManageEmployee(actor, id, enabled, null, ct);
    if (!enabled && target.HasValue) sessions.RemoveFor(target.Value);
    return Results.NoContent();
});

v1.MapPost("/admin/employees", async (HttpContext context, EmployeeRequest input,
    SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    var owner = await Auth.Admin(context, store, sessions, ct);
    var role = input.Role?.Trim().ToUpperInvariant() ?? "PERSONEL";
    if (role is not ("PERSONEL" or "ADMIN")) throw new ApiFailure(400, "Hesap rolü geçersiz.");
    if (role == "ADMIN" && !owner.IsPrimaryAdmin) throw new ApiFailure(403, "Bu işlem için ana admin hesabı gerekir.");
    if (role == "PERSONEL" && input.CanScan) throw new ApiFailure(400, "Okutma yetkisi yönetici hesabına verilebilir.");
    var employeeId = await store.CreateEmployee(
        Input.Required(input.EmployeeNumber, 30, "Personel numarası"),
        Input.Required(input.FullName, 150, "Ad soyad"),
        input.HireDate ?? throw new ApiFailure(400, "İşe giriş tarihini girin."),
        Input.Required(input.Username, 80, "Kullanıcı adı"),
        Credentials.Hash(Input.NewPassword(input.TemporaryPassword)), role, input.CanScan, ct);
    return Results.Ok(new { employeeId });
});

v1.MapPost("/admin/devices", async (HttpContext context, DeviceRequest input,
    SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    await Auth.Admin(context, store, sessions, ct);
    var key = Credentials.NewToken();
    var deviceId = await store.CreateTablet(Input.Required(input.Name, 100, "Tablet adı"), Credentials.Digest(key), ct);
    return Results.Ok(new { deviceId, key });
});

v1.MapDelete("/admin/devices/{id:int}", async (HttpContext context, int id,
    SqlStore store, SessionStore sessions, CancellationToken ct) =>
{
    await Auth.Admin(context, store, sessions, ct);
    if (!await store.DisableTablet(id, ct)) throw new ApiFailure(404, "Tablet bulunamadı.");
    return Results.NoContent();
});


v1.MapPost("/leave", async (HttpContext context, PersonalLeaveRequest input, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var user = await Auth.User(context, store, sessions, ct);
    if (user.Role != "PERSONEL" || user.EmployeeId is not int employee)
        throw new ApiFailure(403, "İzin talebi personel hesabından gönderilir.");
    var type = Input.Required(input.Type, 10, "İzin türü").ToUpperInvariant();
    if (type is not ("YILLIK" or "GUNLUK") || input.StartDate is not DateOnly start ||
        input.EndDate is not DateOnly end || start.Year < 1900 || end.Year > 9998 || end < start || end.DayNumber - start.DayNumber >= 99999)
        throw new ApiFailure(400, "İzin türünü ve tarih aralığını kontrol edin.");
    var note = string.IsNullOrWhiteSpace(input.Note) ? null : Input.Required(input.Note, 500, "Açıklama");
    var leaveId = await store.CreateLeave(user.Id, employee, type, start, end,
        end.DayNumber - start.DayNumber + 1, type == "YILLIK", note, ct);
    return Results.Ok(new { leaveId });
});

v1.MapGet("/admin/performance", async (HttpContext context, DateOnly? date, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    await Auth.Admin(context, store, sessions, ct);
    return Results.Ok(await store.Performance(date ?? ReportPeriods.Today, ct));
});

v1.MapPost("/admin/leave", async (HttpContext context, LeaveRequest input, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var admin = await Auth.Admin(context, store, sessions, ct);
    var type = Input.Required(input.Type, 10, "İzin türü").ToUpperInvariant();
    if (type is not ("YILLIK" or "GUNLUK") || input.EmployeeId <= 0 ||
        input.StartDate is not DateOnly start || input.EndDate is not DateOnly end ||
        input.Days is not decimal days || end < start || days <= 0 || days > 99999.99m ||
        days != decimal.Round(days, 2) || days > end.DayNumber - start.DayNumber + 1 ||
        input.DeductAnnual is not bool deduct)
        throw new ApiFailure(400, "İzin türünü, tarihleri, izin miktarını ve bakiye seçimini kontrol edin.");
    var note = string.IsNullOrWhiteSpace(input.Note) ? null : Input.Required(input.Note, 500, "Açıklama");
    var leaveId = await store.CreateLeave(admin.Id, input.EmployeeId, type, start, end, days, deduct, note, ct);
    return Results.Ok(new { leaveId });
});

v1.MapPost("/admin/leave/{id:long}/approve", async (HttpContext context, long id, bool? deductAnnual, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var admin = await Auth.Admin(context, store, sessions, ct);
    await store.UpdateLeave(admin.Id, id, cancel: false, ct, deductAnnual);
    return Results.NoContent();
});

v1.MapPost("/admin/leave/{id:long}/cancel", async (HttpContext context, long id, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var admin = await Auth.Admin(context, store, sessions, ct);
    await store.UpdateLeave(admin.Id, id, cancel: true, ct);
    return Results.NoContent();
});

v1.MapPost("/admin/annual-leave", async (HttpContext context, LeaveBalanceRequest input, SqlStore store,
    SessionStore sessions, CancellationToken ct) =>
{
    var admin = await Auth.Admin(context, store, sessions, ct);
    var type = Input.Required(input.Type, 10, "Hareket türü").ToUpperInvariant();
    if (type is not ("HAK" or "DEVIR" or "DUZELTME") || input.EmployeeId <= 0 || input.Days == 0 ||
        input.Days is < -99999.99m or > 99999.99m || input.Days != decimal.Round(input.Days, 2) ||
        (type != "DUZELTME" && input.Days < 0))
        throw new ApiFailure(400, "İzin hareketi veya gün miktarı geçersiz.");
    var note = string.IsNullOrWhiteSpace(input.Note) ? null : Input.Required(input.Note, 500, "Açıklama");
    await store.AddLeaveBalance(admin.Id, input.EmployeeId, type, input.Days, note, ct);
    return Results.NoContent();
});


app.Run();

static byte[] ScanCode(ScanRequest input)
{
    var qr = Input.Required(input.Qr, 47, "QR kodu");
    if (!qr.StartsWith("PT1:", StringComparison.Ordinal) || !Credentials.IsToken(qr[4..]))
        throw new ApiFailure(400, "Personel takip QR kodu okunamadı.");
    return Credentials.Digest(qr[4..]);
}

static async Task PrimaryAdmin(HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct)
{
    var user = await Auth.Admin(context, store, sessions, ct);
    if (!user.IsPrimaryAdmin) throw new ApiFailure(403, "Bu işlem için ana admin hesabı gerekir.");
}

static X509Certificate2? LoadCertificate(string? thumbprint)
{
    if (string.IsNullOrWhiteSpace(thumbprint)) return null;
    if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Windows sertifika deposu gerekiyor.");
    using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
    store.Open(OpenFlags.ReadOnly);
    var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint.Replace(" ", ""), validOnly: false);
    var certificate = matches.OfType<X509Certificate2>().FirstOrDefault();
    if (certificate is null || !certificate.HasPrivateKey || DateTime.Now < certificate.NotBefore ||
        DateTime.Now > certificate.NotAfter)
        throw new InvalidOperationException("API için geçerli bir HTTPS sertifikası ve özel anahtar bulunamadı.");
    return certificate;
}

record LoginRequest(string? Username, string? Password);
record PasswordRequest(string? CurrentPassword, string? NewPassword, string? ConfirmPassword = null);
record QrRequest(string? Operation);
record ScanRequest(string? Qr);
record AdminPassword(string? Password);
record EmployeeActive(bool? Active);
record EmployeeRequest(string? EmployeeNumber, string? FullName, DateOnly? HireDate, string? Username, string? TemporaryPassword, string? Role = null, bool CanScan = false);
record DeviceRequest(string? Name);
record ScannerPermission(bool Enabled);
record PersonalLeaveRequest(string? Type, DateOnly? StartDate, DateOnly? EndDate, string? Note);
record LeaveRequest(int EmployeeId, string? Type, DateOnly? StartDate, DateOnly? EndDate, decimal? Days, bool? DeductAnnual, string? Note);
record LeaveBalanceRequest(int EmployeeId, string? Type, decimal Days, string? Note);
