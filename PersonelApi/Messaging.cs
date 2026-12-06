using System.Data;

static class Messaging
{
    public static string? Duty(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Input.Required(text, 120, "Görev");

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPut("/admin/employees/{id:int}/duty", async (HttpContext context, int id, DutyRequest input,
            SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            await Auth.Admin(context, store, sessions, ct);
            await store.SetDuty(id, Duty(input.Duty), ct);
            return Results.NoContent();
        });

        api.MapGet("/messages/unread", async (HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.User(context, store, sessions, ct);
            return Results.Ok(new { count = await store.UnreadMessages(user.Id, ct) });
        });

        api.MapGet("/messages", async (HttpContext context, long? before, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.User(context, store, sessions, ct);
            return Results.Ok(await store.Messages(user.Id, before, false, ct));
        });

        api.MapPost("/messages/{id:long}/read", async (HttpContext context, long id, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.User(context, store, sessions, ct);
            await store.UpdateMessage(user.Id, id, "read", ct);
            return Results.NoContent();
        });

        api.MapDelete("/messages/{id:long}", async (HttpContext context, long id, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.User(context, store, sessions, ct);
            await store.UpdateMessage(user.Id, id, "hide", ct);
            return Results.NoContent();
        });

        var admin = api.MapGroup("/admin/messages");
        admin.MapGet("/recipients", async (HttpContext context, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            await Auth.Admin(context, store, sessions, ct);
            return Results.Ok(await store.MessageRecipients(ct));
        });
        admin.MapGet("", async (HttpContext context, long? before, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.Admin(context, store, sessions, ct);
            return Results.Ok(await store.Messages(user.Id, before, true, ct));
        });
        admin.MapPost("", async (HttpContext context, OutboundMessage input, SqlStore store,
            SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.Admin(context, store, sessions, ct);
            var bulk = input.Audience == "all";
            if (!bulk && (input.Audience != "one" || input.RecipientId is null or <= 0))
                throw new ApiFailure(400, "Mesaj alıcısını seçin.");
            var subject = Input.Required(input.Subject, 120, "Konu");
            var body = Input.Required(input.Body, 3000, "Mesaj");
            var result = await store.SendMessage(user.Id, subject, body, bulk ? null : input.RecipientId,
                input.IncludeAdmins, ct);
            return Results.Ok(result);
        });
        admin.MapGet("/{id:long}/receipts", async (HttpContext context, long id, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.Admin(context, store, sessions, ct);
            return Results.Ok(await store.MessageReceipts(user.Id, id, ct));
        });
        admin.MapDelete("/{id:long}", async (HttpContext context, long id, SqlStore store, SessionStore sessions, CancellationToken ct) =>
        {
            var user = await Auth.Admin(context, store, sessions, ct);
            await store.UpdateMessage(user.Id, id, "retract", ct);
            return Results.NoContent();
        });
    }
}

sealed record DutyRequest(string? Duty);
sealed record OutboundMessage(string? Subject, string? Body, string? Audience, int? RecipientId, bool IncludeAdmins = false);
sealed record MessagePerson(int Id, string FullName, string Username, string Role);
sealed record MessageRow(long Id, string Subject, string Body, string Sender, DateTime SentUtc, DateTime? ReadUtc);
sealed record MessageReceipt(string FullName, string Username, DateTime? ReadUtc);
sealed record MessageSent(long Id, int RecipientCount);

sealed partial class SqlStore
{
    public async Task SetDuty(int id, string? duty, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, "UPDATE personel.Personel SET Gorev = @duty WHERE PersonelId = @id;");
        Add(cmd, "@id", SqlDbType.Int, id);
        Add(cmd, "@duty", SqlDbType.NVarChar, (object?)duty ?? DBNull.Value, 120);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ApiFailure(404, "Personel bulunamadı.");
    }

    public async Task<int> UnreadMessages(int userId, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT COUNT(*) FROM personel.MesajAlici a JOIN personel.Mesaj m ON a.MesajId = m.MesajId
            WHERE a.AliciId = @user AND a.OkunmaUtc IS NULL AND a.SilinmeUtc IS NULL AND m.SilinmeUtc IS NULL;
            """);
        Add(cmd, "@user", SqlDbType.Int, userId);
        return (int)(await cmd.ExecuteScalarAsync(ct) ?? 0);
    }

    public async Task<IReadOnlyList<MessageRow>> Messages(int userId, long? before, bool sent, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, sent ? """
            SELECT TOP (50) m.MesajId, m.Konu, m.Icerik, k.KullaniciAdi, m.GonderimUtc, CAST(NULL AS datetime2)
            FROM personel.Mesaj m JOIN personel.Kullanici k ON k.KullaniciId = m.GonderenId
            WHERE m.GonderenId = @user AND m.SilinmeUtc IS NULL AND m.MesajId < @before
            ORDER BY m.MesajId DESC;
            """ : """
            SELECT TOP (50) m.MesajId, m.Konu, m.Icerik, k.KullaniciAdi, m.GonderimUtc, a.OkunmaUtc
            FROM personel.MesajAlici a JOIN personel.Mesaj m ON a.MesajId = m.MesajId
            JOIN personel.Kullanici k ON k.KullaniciId = m.GonderenId
            WHERE a.AliciId = @user AND a.SilinmeUtc IS NULL AND m.SilinmeUtc IS NULL AND m.MesajId < @before
            ORDER BY m.MesajId DESC;
            """);
        Add(cmd, "@user", SqlDbType.Int, userId);
        Add(cmd, "@before", SqlDbType.BigInt, before ?? long.MaxValue);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        var results = new List<MessageRow>();
        while (await row.ReadAsync(ct))
            results.Add(new(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), ReadUtc(row, 4), ReadOptionalUtc(row, 5)));
        return results;
    }

    public async Task<IReadOnlyList<MessagePerson>> MessageRecipients(CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT k.KullaniciId, p.AdSoyad, k.KullaniciAdi, k.Rol
            FROM personel.Kullanici k LEFT JOIN personel.Personel p ON p.PersonelId = k.PersonelId
            WHERE k.Aktif = 1 AND (p.Aktif = 1 OR (k.PersonelId IS NULL AND k.Rol = 'ADMIN'))
            ORDER BY p.AdSoyad COLLATE Turkish_100_CI_AS, k.KullaniciAdi;
            """);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        var results = new List<MessagePerson>();
        while (await row.ReadAsync(ct))
            results.Add(new(row.GetInt32(0), row.IsDBNull(1) ? row.GetString(2) : row.GetString(1), row.GetString(2), row.GetString(3)));
        return results;
    }

    public async Task<MessageSent> SendMessage(int sender, string subject, string body, int? recipient,
        bool includeAdmins, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SET XACT_ABORT ON;
            SET NOCOUNT ON;
            BEGIN TRANSACTION;
            INSERT INTO personel.Mesaj (GonderenId, Konu, Icerik) VALUES (@sender, @subject, @body);
            DECLARE @id bigint = CONVERT(bigint, SCOPE_IDENTITY());
            INSERT INTO personel.MesajAlici (MesajId, AliciId)
            SELECT @id, k.KullaniciId
            FROM personel.Kullanici k LEFT JOIN personel.Personel p ON p.PersonelId = k.PersonelId
            WHERE k.Aktif = 1 AND (p.Aktif = 1 OR (k.PersonelId IS NULL AND k.Rol = 'ADMIN'))
                AND ((@recipient IS NULL AND (@admins = 1 OR k.Rol = 'PERSONEL')) OR k.KullaniciId = @recipient);
            DECLARE @count int = @@ROWCOUNT;
            IF @count = 0
            BEGIN
                ROLLBACK TRANSACTION;
                RETURN;
            END;
            COMMIT TRANSACTION;
            SELECT @id, @count;
            """);
        Add(cmd, "@sender", SqlDbType.Int, sender);
        Add(cmd, "@subject", SqlDbType.NVarChar, subject, 120);
        Add(cmd, "@body", SqlDbType.NVarChar, body, 3000);
        Add(cmd, "@recipient", SqlDbType.Int, (object?)recipient ?? DBNull.Value);
        Add(cmd, "@admins", SqlDbType.Bit, includeAdmins);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) throw new ApiFailure(404, "Aktif mesaj alıcısı bulunamadı.");
        return new(row.GetInt64(0), row.GetInt32(1));
    }

    public async Task<IReadOnlyList<MessageReceipt>> MessageReceipts(int sender, long id, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT p.AdSoyad, k.KullaniciAdi, a.OkunmaUtc
            FROM personel.Mesaj m JOIN personel.MesajAlici a ON a.MesajId = m.MesajId
            JOIN personel.Kullanici k ON k.KullaniciId = a.AliciId
            LEFT JOIN personel.Personel p ON p.PersonelId = k.PersonelId
            WHERE m.MesajId = @id AND m.GonderenId = @user AND m.SilinmeUtc IS NULL
            ORDER BY p.AdSoyad COLLATE Turkish_100_CI_AS, k.KullaniciAdi;
            """);
        Add(cmd, "@id", SqlDbType.BigInt, id);
        Add(cmd, "@user", SqlDbType.Int, sender);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        var results = new List<MessageReceipt>();
        while (await row.ReadAsync(ct))
            results.Add(new(row.IsDBNull(0) ? row.GetString(1) : row.GetString(0), row.GetString(1), ReadOptionalUtc(row, 2)));
        if (results.Count == 0) throw new ApiFailure(404, "Mesaj bulunamadı.");
        return results;
    }

    public async Task UpdateMessage(int user, long id, string action, CancellationToken ct)
    {
        await using var db = await Open(ct);
        var sql = action switch
        {
            "read" => """
                UPDATE a SET OkunmaUtc = COALESCE(a.OkunmaUtc, SYSUTCDATETIME())
                FROM personel.MesajAlici a JOIN personel.Mesaj m ON m.MesajId = a.MesajId
                WHERE a.MesajId = @id AND a.AliciId = @user AND a.SilinmeUtc IS NULL AND m.SilinmeUtc IS NULL;
                """,
            "hide" => """
                UPDATE personel.MesajAlici SET SilinmeUtc = SYSUTCDATETIME()
                WHERE MesajId = @id AND AliciId = @user AND SilinmeUtc IS NULL;
                """,
            "retract" => """
                UPDATE personel.Mesaj SET SilinmeUtc = SYSUTCDATETIME()
                WHERE MesajId = @id AND GonderenId = @user AND SilinmeUtc IS NULL;
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        await using var cmd = Command(db, sql);
        Add(cmd, "@id", SqlDbType.BigInt, id);
        Add(cmd, "@user", SqlDbType.Int, user);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ApiFailure(404, "Mesaj bulunamadı.");
    }
}
