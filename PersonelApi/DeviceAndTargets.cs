using System.Data;

static class DeviceAndTargets
{
    private const string SecureDeviceCookie = "__Host-personel-device";
    private const string HttpDeviceCookie = "personel-web-device";

    private static string DeviceCookie(HttpContext context) =>
        context.Request.IsHttps ? SecureDeviceCookie : HttpDeviceCookie;
    public static string DeviceSecret(HttpContext context) =>
        context.Request.IsHttps && context.Request.Headers.TryGetValue("X-Personel-Device", out var header) ? header.ToString() :
            context.Request.Cookies[DeviceCookie(context)] ?? "";

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/devices/status", async (HttpContext context, SqlStore store, CancellationToken ct) =>
            Results.Ok(new { linked = await store.IsLinkedDevice(DeviceSecret(context), ct) }));

        api.MapPost("/devices/link", async (HttpContext context, LinkDevice input, SqlStore store, CancellationToken ct) =>
        {
            if (!context.Request.IsHttps && input.Platform == "android") throw new ApiFailure(400, "Android cihazı bağlamak için HTTPS kullanın.");
            if (!Credentials.IsToken(input.Ticket ?? "") || input.Platform is not ("android" or "web"))
                throw new ApiFailure(400, "Bağlama kodunu ve cihaz türünü kontrol edin.");
            var model = Input.Required(input.Model, 150, "Cihaz bilgisi");
            var secret = Credentials.NewToken();
            await store.LinkDevice(Credentials.Digest(input.Ticket!), Credentials.Digest(secret), input.Platform, model, DeviceSecret(context), ct);
            if (input.Platform == "android") return Results.Ok(new { deviceSecret = secret });
            context.Response.Cookies.Append(DeviceCookie(context), secret, new CookieOptions {
                Path = "/", HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(365)
            });
            return Results.Ok(new { linked = true });
        }).RequireRateLimiting("login");

        api.MapGet("/admin/targets", async (HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            await Auth.Admin(context, store, sessions, ct);
            return Results.Ok(await store.GetTargets(ct));
        });
        api.MapPut("/admin/targets", async (HttpContext context, WorkTargets input, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            await Auth.Admin(context, store, sessions, ct);
            if (!ValidHours(input.Daily, 24) || !ValidHours(input.Weekly, 168) || !ValidHours(input.Monthly, 744))
                throw new ApiFailure(400, "Saatleri geçerli aralıkta ve en fazla iki ondalıkla girin.");
            await store.SaveTargets(input, ct);
            return Results.NoContent();
        });
        api.MapGet("/admin/performance/export", async (HttpContext context, string period, DateOnly date,
            SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            await Auth.Admin(context, store, sessions, ct);
            var targets = await store.GetTargets(ct);
            var plan = ExcelWorkReport.Plan(period, date, targets);
            var people = await store.ExportWork(plan, ct);
            return Results.File(ExcelWorkReport.Write(plan, people),
                "application/vnd.ms-excel", plan.Name);
        });
    }

    private static bool ValidHours(decimal? value, int limit) =>
        value is null || (value > 0 && value <= limit && decimal.Round(value.Value, 2) == value);
}

sealed record LinkDevice(string? Ticket, string? Platform, string? Model);
sealed record WorkTargets(decimal? Daily, decimal? Weekly, decimal? Monthly);

sealed partial class SqlStore
{
    public async Task<bool> IsLinkedDevice(string key, CancellationToken ct, int? userId = null)
    {
        if (!Credentials.IsToken(key)) return false;
        await using var db = await Open(ct);
        await using var cmd = Command(db, "SELECT 1 FROM personel.BagliCihaz WHERE AnahtarOzeti = @key AND YenilendiUtc IS NULL AND (@user IS NULL OR KullaniciId = @user);");
        Add(cmd, "@key", SqlDbType.Binary, Credentials.Digest(key), 32);
        Add(cmd, "@user", SqlDbType.Int, (object?)userId ?? DBNull.Value);
        return await cmd.ExecuteScalarAsync(ct) is 1;
    }

    public async Task ClaimDevice(string key, int id, CancellationToken ct)
    {
        if (!Credentials.IsToken(key)) throw DeviceLinkRequired();
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SET NOCOUNT ON;
            UPDATE personel.BagliCihaz SET KullaniciId = @user
            WHERE AnahtarOzeti = @key AND YenilendiUtc IS NULL AND KullaniciId IS NULL;
            SELECT d.KullaniciId, k.KullaniciAdi
            FROM personel.BagliCihaz d JOIN personel.Kullanici k ON k.KullaniciId = d.KullaniciId
            WHERE d.AnahtarOzeti = @key AND d.YenilendiUtc IS NULL;
            """);
        Add(cmd, "@key", SqlDbType.Binary, Credentials.Digest(key), 32);
        Add(cmd, "@user", SqlDbType.Int, id);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) throw DeviceLinkRequired();
        if (row.GetInt32(0) != id)
            throw new ApiFailure(409, $"Bu cihaz '{row.GetString(1)}' kullanıcısına bağlı.");
    }

    private static ApiFailure DeviceLinkRequired() =>
        new(428, "Bu cihaz bağlı değil. HTA içinden Bağlı Cihazlar → Yeni Ekle işlemini kullanın.");

    public async Task LinkDevice(byte[] ticket, byte[] key, string platform, string model, string previous, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SET NOCOUNT ON;
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            UPDATE personel.BagliCihaz
            SET AnahtarOzeti = @key, Platform = @platform, Model = @model, BaglanmaUtc = SYSUTCDATETIME()
            WHERE BiletOzeti = @ticket AND BiletBitisUtc > SYSUTCDATETIME() AND AnahtarOzeti IS NULL;
            DECLARE @changed int = @@ROWCOUNT;
            IF @changed = 1 AND @previous IS NOT NULL
                UPDATE personel.BagliCihaz SET YenilendiUtc = SYSUTCDATETIME()
                WHERE AnahtarOzeti = @previous AND YenilendiUtc IS NULL;
            COMMIT TRANSACTION;
            SELECT @changed;
            """);
        Add(cmd, "@ticket", SqlDbType.Binary, ticket, 32);
        Add(cmd, "@key", SqlDbType.Binary, key, 32);
        Add(cmd, "@platform", SqlDbType.VarChar, platform, 10);
        Add(cmd, "@model", SqlDbType.NVarChar, model, 150);
        Add(cmd, "@previous", SqlDbType.Binary, Credentials.IsToken(previous) ? Credentials.Digest(previous) : DBNull.Value, 32);
        if (await cmd.ExecuteScalarAsync(ct) is not 1)
            throw new ApiFailure(409, "Bağlama kodu kullanılmış veya süresi dolmuş. HTA'dan yeni kod alın.");
    }

    public async Task<WorkTargets> GetTargets(CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, "SELECT Gun, Hafta, Ay FROM personel.CalismaHedefi WHERE Id = 1;");
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return new(null, null, null);
        return new(row.IsDBNull(0) ? null : row.GetDecimal(0), row.IsDBNull(1) ? null : row.GetDecimal(1),
            row.IsDBNull(2) ? null : row.GetDecimal(2));
    }

    public async Task SaveTargets(WorkTargets targets, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, "UPDATE personel.CalismaHedefi SET Gun=@gun, Hafta=@hafta, Ay=@ay WHERE Id=1;");
        foreach (var (name, value) in new[] { ("@gun", targets.Daily), ("@hafta", targets.Weekly), ("@ay", targets.Monthly) })
        {
            var parameter = cmd.Parameters.Add(name, SqlDbType.Decimal);
            parameter.Precision = 6;
            parameter.Scale = 2;
            parameter.Value = (object?)value ?? DBNull.Value;
        }
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ExcelEmployee>> ExportWork(ExcelPlan plan, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT PersonelId, AdSoyad FROM personel.Personel WHERE Aktif=1 OR EXISTS
                (SELECT 1 FROM personel.Mesai m WHERE m.PersonelId=personel.Personel.PersonelId AND m.GirisUtc<@end AND m.CikisUtc>@start)
                ORDER BY AdSoyad COLLATE Turkish_100_CI_AS, PersonelId;
            SELECT m.PersonelId, m.MesaiId, m.GirisUtc, m.CikisUtc, b.MolaId, b.BaslangicUtc, b.BitisUtc
            FROM personel.Mesai m LEFT JOIN personel.Mola b ON b.MesaiId=m.MesaiId AND b.BitisUtc IS NOT NULL
            WHERE m.GirisUtc<@end AND m.CikisUtc>@start
            ORDER BY m.PersonelId,m.MesaiId,b.MolaId;
            """);
        Add(cmd,"@start",SqlDbType.DateTime2,plan.Columns.First(c=>c.Range != null).Range!.Start);
        Add(cmd,"@end",SqlDbType.DateTime2,plan.Columns.Last(c=>c.Range != null).Range!.End);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        var list = new Dictionary<int,ExcelEmployee>();
        while (await row.ReadAsync(ct)) list.Add(row.GetInt32(0), new(row.GetString(1), new()));
        await row.NextResultAsync(ct);
        while (await row.ReadAsync(ct))
        {
            if (!list.TryGetValue(row.GetInt32(0), out var person)) continue;
            var id = row.GetInt64(1);
            if (!person.Shifts.TryGetValue(id, out var shift))
                person.Shifts.Add(id, shift = new(id, ReadUtc(row,2), ReadOptionalUtc(row,3), []));
            if (!row.IsDBNull(4)) shift.Breaks.Add(new(row.GetInt64(4), ReadUtc(row,5), ReadOptionalUtc(row,6)));
        }
        return list.Values.ToArray();
    }
}
