using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

sealed class SqlStore(IConfiguration configuration)
{
    private readonly string configPath = Path.GetFullPath(configuration["config"] ?? "config.ini", AppContext.BaseDirectory);
    private static readonly string ScanSql = LoadScanSql();

    private async Task<SqlConnection> Open(CancellationToken ct)
    {
        var options = new ConfigurationBuilder().AddIniFile(configPath, optional: false).Build();
        if (options["SQL:ConfigVersion"] != "1") throw new InvalidOperationException("config.ini sürümü geçersiz.");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = options["SQL:Server"] ?? throw new InvalidOperationException("SQL sunucusu tanımlı değil."),
            InitialCatalog = options["SQL:Database"] ?? throw new InvalidOperationException("Veritabanı tanımlı değil."),
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = bool.TryParse(options["SQL:TrustServerCertificate"], out var trust) && trust,
            ApplicationName = "PersonelApi",
            ConnectTimeout = 5
        };
        switch (options["SQL:Authentication"])
        {
            case "Windows":
                connectionString.IntegratedSecurity = true;
                break;
            case "Sql":
                connectionString.UserID = options["SQL:SqlUser"] ?? throw new InvalidOperationException("SQL hesabı tanımlı değil.");
                connectionString.Password = ReadSqlPassword(options);
                break;
            default:
                throw new InvalidOperationException("SQL kimlik doğrulama ayarı geçersiz.");
        }
        var connection = new SqlConnection(connectionString.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var settings = Command(connection, """
                SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON;
                SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON;
                SET NUMERIC_ROUNDABORT OFF;
                """);
            await settings.ExecuteNonQueryAsync(ct);
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    private static string ReadSqlPassword(IConfiguration options)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows DPAPI gerekiyor.");
        var servicePassword = options["SQL:SqlPasswordDpapiMachine"];
        var existingPassword = options["SQL:SqlPasswordDpapi"];
        var useMachine = !string.IsNullOrWhiteSpace(servicePassword);
        var raw = Convert.FromHexString((useMachine ? servicePassword : existingPassword)
            ?? throw new InvalidOperationException("SQL parolası tanımlı değil."));
        var password = ProtectedData.Unprotect(raw, null, useMachine ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser);
        try { return Encoding.Unicode.GetString(password); }
        finally { CryptographicOperations.ZeroMemory(password); }
    }

    public async Task<bool> Ready(CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT CASE WHEN OBJECT_ID(N'personel.SemaSurumu', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.Kullanici', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.Personel', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.OkutmaCihazi', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.QrOturumu', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.Mesai', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.Mola', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.Izin', N'U') IS NOT NULL
                AND OBJECT_ID(N'personel.YillikIzinHareketi', N'U') IS NOT NULL
                THEN 1 ELSE 0 END;
            """);
        return (int)(await cmd.ExecuteScalarAsync(ct) ?? 0) == 1;
    }

    public Task<UserRow?> User(string username, CancellationToken ct) =>
        ReadUser("k.KullaniciAdi = @value", SqlDbType.NVarChar, username, 80, ct);
    public Task<UserRow?> User(int id, CancellationToken ct) =>
        ReadUser("k.KullaniciId = @value", SqlDbType.Int, id, 0, ct);

    private async Task<UserRow?> ReadUser(string filter, SqlDbType type, object value, int size, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT k.KullaniciId, k.PersonelId, k.ParolaOzeti, k.Rol, k.ParolaDegistirmeli,
                   CAST(CASE WHEN k.Aktif = 1 AND (p.Aktif = 1 OR (k.Rol = 'ADMIN' AND k.PersonelId IS NULL)) THEN 1 ELSE 0 END AS bit),
                   k.KullaniciAdi, CAST(CASE WHEN k.Rol = 'ADMIN' AND d.Aktif = 1 THEN 1 ELSE 0 END AS bit)
            FROM personel.Kullanici k LEFT JOIN personel.Personel p ON p.PersonelId = k.PersonelId
            LEFT JOIN personel.OkutmaCihazi d ON d.AnahtarOzeti = HASHBYTES('SHA2_256', @scannerDomain + CONVERT(varchar(11), k.KullaniciId))
            WHERE
            """ + " " + filter);
        Add(cmd, "@value", type, value, size);
        Add(cmd, "@scannerDomain", SqlDbType.VarChar, Credentials.AdminScannerDomain, 64);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        return new UserRow(row.GetInt32(0), row.IsDBNull(1) ? null : row.GetInt32(1), row.GetString(2),
            row.GetString(3), row.GetBoolean(4), row.GetBoolean(5), row.GetString(6), row.GetBoolean(7));
    }

    public async Task ChangePassword(UserRow user, string newHash, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            UPDATE personel.Kullanici SET ParolaOzeti = @new, ParolaDegistirmeli = 0
            WHERE KullaniciId = @id AND Aktif = 1 AND ParolaOzeti COLLATE Latin1_General_100_BIN2 = @old;
            """);
        Add(cmd, "@id", SqlDbType.Int, user.Id);
        Add(cmd, "@old", SqlDbType.NVarChar, user.PasswordHash, 512);
        Add(cmd, "@new", SqlDbType.NVarChar, newHash, 512);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ApiFailure(409, "Parola değişti. Yeniden giriş yapın.");
    }

    public async Task<DateTime> IssueQr(int employeeId, string operation, byte[] hash, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            INSERT INTO personel.QrOturumu (PersonelId, IslemTuru, KodOzeti)
            OUTPUT inserted.BitisUtc
            SELECT PersonelId, @operation, @hash
            FROM personel.Personel WHERE PersonelId = @employee AND Aktif = 1;
            """);
        Add(cmd, "@employee", SqlDbType.Int, employeeId);
        Add(cmd, "@operation", SqlDbType.VarChar, operation, 15);
        Add(cmd, "@hash", SqlDbType.Binary, hash, 32);
        if (await cmd.ExecuteScalarAsync(ct) is not DateTime expires)
            throw new ApiFailure(403, "Personel aktif değil.");
        return Utc(expires);
    }

    public async Task<ScanResult> Scan(byte[] tabletHash, byte[] qrHash, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, ScanSql);
        Add(cmd, "@CihazAnahtarOzeti", SqlDbType.Binary, tabletHash, 32);
        Add(cmd, "@KodOzeti", SqlDbType.Binary, qrHash, 32);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new ApiFailure(500, "Okutma sonucu alınamadı.");
        return new ScanResult(reader.GetString(0), reader.GetString(1));
    }

    public async Task<IReadOnlyList<EmployeeRow>> Employees(bool includeInactive, HashSet<int> onlineUsers, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT p.PersonelId, p.PersonelNo, p.AdSoyad, p.IseGirisTarihi, p.Aktif, k.KullaniciAdi, k.Rol,
                   pending.Total, pending.Annual, pending.FirstDate, k.KullaniciId,
                   m.GirisUtc, b.BaslangicUtc, absence.BaslangicTarihi, absence.BitisTarihi
            FROM personel.Personel p LEFT JOIN personel.Kullanici k ON k.PersonelId = p.PersonelId
            OUTER APPLY (
                SELECT COUNT(*) AS Total, COUNT(CASE WHEN i.IzinTuru = 'YILLIK' THEN 1 END) AS Annual,
                       MIN(i.BaslangicTarihi) AS FirstDate
                FROM personel.Izin i WHERE i.PersonelId = p.PersonelId AND i.Durum = 'BEKLIYOR'
            ) pending
            LEFT JOIN personel.Mesai m ON m.PersonelId = p.PersonelId AND m.CikisUtc IS NULL
            LEFT JOIN personel.Mola b ON b.MesaiId = m.MesaiId AND b.BitisUtc IS NULL
            OUTER APPLY (
                SELECT TOP (1) i.BaslangicTarihi, i.BitisTarihi
                FROM personel.Izin i WHERE i.PersonelId = p.PersonelId AND i.Durum = 'ONAYLI'
                AND @today BETWEEN i.BaslangicTarihi AND i.BitisTarihi
                ORDER BY i.BaslangicTarihi, i.BitisTarihi DESC, i.IzinId
            ) absence
            WHERE @includeInactive = 1 OR p.Aktif = 1
            ORDER BY p.AdSoyad, p.PersonelId;
            """);
        Add(cmd, "@includeInactive", SqlDbType.Bit, includeInactive);
        Add(cmd, "@today", SqlDbType.Date, ReportPeriods.Today.ToDateTime(TimeOnly.MinValue));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<EmployeeRow>();
        while (await reader.ReadAsync(ct))
            list.Add(new EmployeeRow(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                DateOnly.FromDateTime(reader.GetDateTime(3)), reader.GetBoolean(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetInt32(7), reader.GetInt32(8),
                reader.IsDBNull(9) ? null : DateOnly.FromDateTime(reader.GetDateTime(9)),
                reader.GetBoolean(4) && !reader.IsDBNull(10) && onlineUsers.Contains(reader.GetInt32(10)),
                ReadOptionalUtc(reader, 11), ReadOptionalUtc(reader, 12),
                reader.IsDBNull(13) ? null : DateOnly.FromDateTime(reader.GetDateTime(13)),
                reader.IsDBNull(14) || reader.GetDateTime(14).Date == DateTime.MaxValue.Date ? null : DateOnly.FromDateTime(reader.GetDateTime(14)).AddDays(1)));
        return list;
    }

    public async Task<int?> ManageEmployee(UserRow actor, int employeeId, bool? active, string? passwordHash, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            DECLARE @role varchar(10), @target int, @username nvarchar(80);
            IF NOT EXISTS (SELECT 1 FROM personel.Personel WITH (UPDLOCK, HOLDLOCK) WHERE PersonelId = @employee)
            BEGIN
                ROLLBACK TRANSACTION;
                SELECT -1;
                RETURN;
            END;
            SELECT @target = KullaniciId, @role = Rol, @username = KullaniciAdi
            FROM personel.Kullanici WITH (UPDLOCK, HOLDLOCK) WHERE PersonelId = @employee;
            IF @target = @actor OR @username COLLATE Latin1_General_100_BIN2 = N'admin'
                OR (@role = 'ADMIN' AND @primary = 0)
            BEGIN
                ROLLBACK TRANSACTION;
                SELECT -2;
                RETURN;
            END;
            IF @hash IS NOT NULL AND @target IS NULL
            BEGIN
                ROLLBACK TRANSACTION;
                SELECT -3;
                RETURN;
            END;
            IF @active IS NOT NULL
            BEGIN
                UPDATE personel.Personel SET Aktif = @active WHERE PersonelId = @employee;
                UPDATE personel.Kullanici SET Aktif = @active WHERE KullaniciId = @target;
            END;
            IF @hash IS NOT NULL
                UPDATE personel.Kullanici SET ParolaOzeti = @hash, ParolaDegistirmeli = 1 WHERE KullaniciId = @target;
            COMMIT TRANSACTION;
            SELECT @target;
            """);
        Add(cmd, "@employee", SqlDbType.Int, employeeId);
        Add(cmd, "@actor", SqlDbType.Int, actor.Id);
        Add(cmd, "@primary", SqlDbType.Bit, actor.IsPrimaryAdmin);
        Add(cmd, "@active", SqlDbType.Bit, (object?)active ?? DBNull.Value);
        Add(cmd, "@hash", SqlDbType.NVarChar, (object?)passwordHash ?? DBNull.Value, 512);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result switch
        {
            -1 => throw new ApiFailure(404, "Personel bulunamadı."),
            -2 => throw new ApiFailure(403, "Bu hesabı değiştirme yetkiniz yok."),
            -3 => throw new ApiFailure(404, "Personelin kullanıcı hesabı yok."),
            int id => id,
            _ => null
        };
    }

    public async Task<int> CreateEmployee(string number, string fullName, DateOnly hireDate,
        string username, string hash, string role, bool canScan, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SET XACT_ABORT ON;
            BEGIN TRY
                BEGIN TRANSACTION;
                INSERT INTO personel.Personel (PersonelNo, AdSoyad, IseGirisTarihi)
                VALUES (@number, @name, @date);
                DECLARE @id int = CONVERT(int, SCOPE_IDENTITY());
                INSERT INTO personel.Kullanici (PersonelId, KullaniciAdi, ParolaOzeti, Rol)
                VALUES (@id, @username, @hash, @role);
                DECLARE @userId int = CONVERT(int, SCOPE_IDENTITY());
                IF @canScan = 1
                    INSERT INTO personel.OkutmaCihazi (CihazAdi, CihazTuru, AnahtarOzeti)
                    VALUES (N'Yönetici hesabı #' + CONVERT(nvarchar(11), @userId), 'TABLET',
                            HASHBYTES('SHA2_256', @scannerDomain + CONVERT(varchar(11), @userId)));
                COMMIT TRANSACTION;
                SELECT @id;
            END TRY
            BEGIN CATCH
                IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
                THROW;
            END CATCH;
            """);
        Add(cmd, "@number", SqlDbType.NVarChar, number, 30);
        Add(cmd, "@name", SqlDbType.NVarChar, fullName, 150);
        Add(cmd, "@date", SqlDbType.Date, hireDate.ToDateTime(TimeOnly.MinValue));
        Add(cmd, "@username", SqlDbType.NVarChar, username, 80);
        Add(cmd, "@hash", SqlDbType.NVarChar, hash, 512);
        Add(cmd, "@role", SqlDbType.VarChar, role, 10);
        Add(cmd, "@canScan", SqlDbType.Bit, canScan);
        Add(cmd, "@scannerDomain", SqlDbType.VarChar, Credentials.AdminScannerDomain, 64);
        return (int)(await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Personel kaydedilmedi."));
    }

    public async Task<IReadOnlyList<AdminScanner>> AdminScanners(CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT k.KullaniciId, k.KullaniciAdi, p.AdSoyad,
                   CAST(CASE WHEN d.Aktif = 1 THEN 1 ELSE 0 END AS bit)
            FROM personel.Kullanici k
            LEFT JOIN personel.Personel p ON k.PersonelId = p.PersonelId
            LEFT JOIN personel.OkutmaCihazi d ON d.AnahtarOzeti = HASHBYTES('SHA2_256', @scannerDomain + CONVERT(varchar(11), k.KullaniciId))
            WHERE k.Rol = 'ADMIN' AND k.Aktif = 1
            ORDER BY k.KullaniciAdi;
            """);
        Add(cmd, "@scannerDomain", SqlDbType.VarChar, Credentials.AdminScannerDomain, 64);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        var list = new List<AdminScanner>();
        while (await row.ReadAsync(ct))
            list.Add(new AdminScanner(row.GetInt32(0), row.GetString(1), row.IsDBNull(2) ? row.GetString(1) : row.GetString(2), row.GetBoolean(3)));
        return list;
    }

    public async Task<bool> SetAdminScanner(int userId, bool enabled, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            IF NOT EXISTS (SELECT 1 FROM personel.Kullanici WITH (HOLDLOCK)
                WHERE KullaniciId = @id AND Rol = 'ADMIN' AND Aktif = 1)
            BEGIN
                ROLLBACK TRANSACTION;
                SELECT CAST(0 AS bit);
                RETURN;
            END;
            UPDATE personel.OkutmaCihazi WITH (UPDLOCK, HOLDLOCK) SET Aktif = @enabled
            WHERE AnahtarOzeti = @digest;
            IF @@ROWCOUNT = 0 AND @enabled = 1
                INSERT INTO personel.OkutmaCihazi (CihazAdi, CihazTuru, AnahtarOzeti)
                VALUES (N'Yönetici hesabı #' + CONVERT(nvarchar(11), @id), 'TABLET', @digest);
            COMMIT TRANSACTION;
            SELECT CAST(1 AS bit);
            """);
        Add(cmd, "@id", SqlDbType.Int, userId);
        Add(cmd, "@enabled", SqlDbType.Bit, enabled);
        Add(cmd, "@digest", SqlDbType.Binary, Credentials.AdminScannerDigest(userId), 32);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    public async Task<int> CreateTablet(string name, byte[] hash, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            INSERT INTO personel.OkutmaCihazi (CihazAdi, CihazTuru, AnahtarOzeti)
            OUTPUT inserted.CihazId
            VALUES (@name, 'TABLET', @hash);
            """);
        Add(cmd, "@name", SqlDbType.NVarChar, name, 100);
        Add(cmd, "@hash", SqlDbType.Binary, hash, 32);
        return (int)(await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Tablet kaydedilmedi."));
    }

    public async Task<bool> DisableTablet(int id, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            UPDATE personel.OkutmaCihazi SET Aktif = 0 WHERE CihazId = @device AND CihazTuru = 'TABLET';
            """);
        Add(cmd, "@device", SqlDbType.Int, id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<WorkReport> Report(int employeeId, DateOnly date, CancellationToken ct)
    {
        var periods = ReportPeriods.For(date);
        var start = periods.Min(x => x.Start);
        var end = periods.Max(x => x.End);
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT AdSoyad FROM personel.Personel WHERE PersonelId = @id;

            SELECT m.MesaiId, m.GirisUtc, m.CikisUtc, b.MolaId, b.BaslangicUtc, b.BitisUtc,
                (SELECT COUNT(*) FROM personel.Mesai AS previous
                 WHERE previous.PersonelId = m.PersonelId AND previous.GirisUtc >= dayStart.Utc
                   AND (previous.GirisUtc < m.GirisUtc OR (previous.GirisUtc = m.GirisUtc AND previous.MesaiId <= m.MesaiId)))
            FROM personel.Mesai AS m LEFT JOIN personel.Mola AS b ON b.MesaiId = m.MesaiId
            CROSS APPLY (VALUES (CONVERT(date, m.GirisUtc AT TIME ZONE 'UTC' AT TIME ZONE 'Turkey Standard Time'))) AS localDay(Value)
            CROSS APPLY (VALUES (CONVERT(datetime2, (CONVERT(datetime2, localDay.Value)
                AT TIME ZONE 'Turkey Standard Time') AT TIME ZONE 'UTC'))) AS dayStart(Utc)
            WHERE m.PersonelId = @id AND m.GirisUtc < @end AND (m.CikisUtc IS NULL OR m.CikisUtc > @start)
            ORDER BY m.GirisUtc, m.MesaiId, b.BaslangicUtc;

            SELECT IzinId, IzinTuru, BaslangicTarihi, BitisTarihi, GunMiktari, YillikIzindenDus, Durum
            FROM personel.Izin
            WHERE PersonelId = @id AND BaslangicTarihi <= @lastDate AND BitisTarihi >= @firstDate
            ORDER BY BaslangicTarihi, IzinId;

            SELECT COALESCE(SUM(GunDegisimi), 0) FROM personel.YillikIzinHareketi WHERE PersonelId = @id;
            """);
        Add(cmd, "@id", SqlDbType.Int, employeeId);
        Add(cmd, "@start", SqlDbType.DateTime2, start);
        Add(cmd, "@end", SqlDbType.DateTime2, end);
        Add(cmd, "@firstDate", SqlDbType.Date, periods.Min(x => x.First).ToDateTime(TimeOnly.MinValue));
        Add(cmd, "@lastDate", SqlDbType.Date, periods.Max(x => x.Last).ToDateTime(TimeOnly.MinValue));
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) throw new ApiFailure(404, "Personel bulunamadı.");
        var name = row.GetString(0);
        var shifts = new Dictionary<long, Shift>();
        await row.NextResultAsync(ct);
        while (await row.ReadAsync(ct))
        {
            var id = row.GetInt64(0);
            if (!shifts.TryGetValue(id, out var shift))
            {
                shift = new Shift(id, ReadUtc(row, 1), ReadOptionalUtc(row, 2), [], row.GetInt32(6));
                shifts.Add(id, shift);
            }
            if (!row.IsDBNull(3)) shift.Breaks.Add(new Break(row.GetInt64(3), ReadUtc(row, 4), ReadOptionalUtc(row, 5)));
        }

        var leave = new List<Leave>();
        await row.NextResultAsync(ct);
        while (await row.ReadAsync(ct))
            leave.Add(new Leave(row.GetInt64(0), row.GetString(1), DateOnly.FromDateTime(row.GetDateTime(2)),
                DateOnly.FromDateTime(row.GetDateTime(3)), row.GetDecimal(4), row.GetBoolean(5), row.GetString(6)));
        await row.NextResultAsync(ct);
        await row.ReadAsync(ct);
        return new WorkReport(employeeId, name, periods.Select(p => ReportPeriods.Summarize(p, shifts.Values)).ToArray(),
            shifts.Values.ToArray(), leave, row.GetDecimal(0));
    }

    public async Task<PerformanceReport> Performance(DateOnly date, CancellationToken ct)
    {
        var month = ReportPeriods.For(date).Single(period => period.Kind == "month");
        var days = Enumerable.Range(0, month.Last.DayNumber - month.First.DayNumber + 1)
            .Select(offset => ReportPeriods.Day(month.First.AddDays(offset))).ToArray();
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT PersonelId, AdSoyad, Aktif FROM personel.Personel ORDER BY AdSoyad, PersonelId;
            SELECT m.PersonelId, m.MesaiId, m.GirisUtc, m.CikisUtc, b.MolaId, b.BaslangicUtc, b.BitisUtc
            FROM personel.Mesai m LEFT JOIN personel.Mola b ON b.MesaiId = m.MesaiId
            WHERE m.GirisUtc < @end AND (m.CikisUtc IS NULL OR m.CikisUtc > @start)
            ORDER BY m.PersonelId, m.MesaiId, b.BaslangicUtc;
            """);
        Add(cmd, "@start", SqlDbType.DateTime2, month.Start);
        Add(cmd, "@end", SqlDbType.DateTime2, month.End);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var people = new List<(int Id, string Name, bool Active)>();
        while (await reader.ReadAsync(ct)) people.Add((reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2)));
        var shifts = new Dictionary<int, Dictionary<long, Shift>>();
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var employee = reader.GetInt32(0);
            if (!shifts.TryGetValue(employee, out var entries)) shifts.Add(employee, entries = []);
            var id = reader.GetInt64(1);
            if (!entries.TryGetValue(id, out var shift))
                entries.Add(id, shift = new Shift(id, ReadUtc(reader, 2), ReadOptionalUtc(reader, 3), []));
            if (!reader.IsDBNull(4))
                shift.Breaks.Add(new Break(reader.GetInt64(4), ReadUtc(reader, 5), ReadOptionalUtc(reader, 6)));
        }
        var daily = new (long Net, long Break, int People)[days.Length];
        var breakdown = days.Select(_ => new List<PerformanceDayEmployee>()).ToArray();
        var employees = new List<PerformanceEmployee>();
        foreach (var person in people)
        {
            IEnumerable<Shift> entries = shifts.TryGetValue(person.Id, out var records) ? records.Values : Array.Empty<Shift>();
            var total = ReportPeriods.Summarize(month, entries);
            var workedDays = 0;
            for (var index = 0; index < days.Length; index++)
            {
                var day = ReportPeriods.Summarize(days[index], entries);
                var worked = day.GrossSeconds > 0 || day.OpenShifts > 0;
                if (worked) workedDays++;
                daily[index].Net += day.NetSeconds;
                daily[index].Break += day.BreakSeconds;
                if (worked) daily[index].People++;
                if (day.NetSeconds > 0 || day.BreakSeconds > 0)
                    breakdown[index].Add(new PerformanceDayEmployee(person.Id, person.Name, day.NetSeconds, day.BreakSeconds));
            }
            employees.Add(new PerformanceEmployee(person.Id, person.Name, person.Active, workedDays,
                total.NetSeconds, total.BreakSeconds, total.OpenShifts));
        }
        return new PerformanceReport(month.First, month.Last, employees.OrderByDescending(person => person.NetSeconds).ToArray(),
            days.Select((day, index) => new PerformanceDay(day.First, daily[index].Net, daily[index].Break, daily[index].People, breakdown[index])).ToArray());
    }

    public async Task<long> CreateLeave(int admin, int employee, string type, DateOnly start, DateOnly end,
        decimal days, bool deduct, string? note, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            INSERT INTO personel.Izin
                (PersonelId, IzinTuru, BaslangicTarihi, BitisTarihi, GunMiktari, YillikIzindenDus, Aciklama, OlusturanKullaniciId)
            SELECT PersonelId, @type, @start, @end, @days, @deduct, @note, @admin
            FROM personel.Personel WHERE PersonelId = @employee AND Aktif = 1;
            SELECT CASE WHEN @@ROWCOUNT = 1 THEN CONVERT(bigint, SCOPE_IDENTITY()) END;
            """);
        Add(cmd, "@admin", SqlDbType.Int, admin);
        Add(cmd, "@employee", SqlDbType.Int, employee);
        Add(cmd, "@type", SqlDbType.VarChar, type, 10);
        Add(cmd, "@start", SqlDbType.Date, start.ToDateTime(TimeOnly.MinValue));
        Add(cmd, "@end", SqlDbType.Date, end.ToDateTime(TimeOnly.MinValue));
        AddDays(cmd, days);
        Add(cmd, "@deduct", SqlDbType.Bit, deduct);
        Add(cmd, "@note", SqlDbType.NVarChar, (object?)note ?? DBNull.Value, 500);
        if (await cmd.ExecuteScalarAsync(ct) is not long id) throw new ApiFailure(404, "Aktif personel bulunamadı.");
        return id;
    }

    public async Task UpdateLeave(int admin, long id, bool cancel, CancellationToken ct, bool? deductAnnual = null)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, cancel ? """
            UPDATE personel.Izin
            SET Durum = 'IPTAL', IptalEdenKullaniciId = @admin, IptalUtc = SYSUTCDATETIME()
            WHERE IzinId = @id AND Durum IN ('BEKLIYOR', 'ONAYLI');
            SELECT @@ROWCOUNT;
            """ : """
            UPDATE personel.Izin
            SET Durum = 'ONAYLI', OnaylayanKullaniciId = @admin, OnayUtc = SYSUTCDATETIME(),
                YillikIzindenDus = COALESCE(@deduct, YillikIzindenDus)
            WHERE IzinId = @id AND Durum = 'BEKLIYOR';
            SELECT @@ROWCOUNT;
            """);
        Add(cmd, "@admin", SqlDbType.Int, admin);
        Add(cmd, "@id", SqlDbType.BigInt, id);
        if (!cancel) Add(cmd, "@deduct", SqlDbType.Bit, (object?)deductAnnual ?? DBNull.Value);
        if ((int)(await cmd.ExecuteScalarAsync(ct) ?? 0) != 1)
            throw new ApiFailure(409, "İzin kaydı bulunamadı veya bu işleme uygun değil.");
    }

    public async Task AddLeaveBalance(int admin, int employee, string type, decimal days, string? note, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            INSERT INTO personel.YillikIzinHareketi (PersonelId, HareketTuru, GunDegisimi, IslemYapanKullaniciId, Aciklama)
            SELECT PersonelId, @type, @days, @admin, @note
            FROM personel.Personel WHERE PersonelId = @employee AND Aktif = 1;
            """);
        Add(cmd, "@admin", SqlDbType.Int, admin);
        Add(cmd, "@employee", SqlDbType.Int, employee);
        Add(cmd, "@type", SqlDbType.VarChar, type, 10);
        AddDays(cmd, days);
        Add(cmd, "@note", SqlDbType.NVarChar, (object?)note ?? DBNull.Value, 500);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ApiFailure(404, "Aktif personel bulunamadı.");
    }

    private static void AddDays(SqlCommand cmd, decimal days)
    {
        var parameter = cmd.Parameters.Add("@days", SqlDbType.Decimal);
        parameter.Precision = 7;
        parameter.Scale = 2;
        parameter.Value = days;
    }


    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    public async Task<StaffDashboard> WorkStatus(int employeeId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var today = ReportPeriods.For(ReportPeriods.Today).Single(p => p.Kind == "day");
        await using var db = await Open(ct);
        await using var cmd = Command(db, """
            SELECT p.AdSoyad, m.GirisUtc, m.CikisUtc, b.OpenBreakUtc, COALESCE(b.BreakSeconds, 0),
                CASE WHEN m.GirisUtc >= @start AND m.GirisUtc < @dayEnd THEN
                    (SELECT COUNT(*) FROM personel.Mesai AS previous
                     WHERE previous.PersonelId = p.PersonelId AND previous.GirisUtc >= @start
                       AND (previous.GirisUtc < m.GirisUtc OR (previous.GirisUtc = m.GirisUtc AND previous.MesaiId <= m.MesaiId)))
                    ELSE 0 END
            FROM personel.Personel p
            OUTER APPLY (
                SELECT TOP (1) s.MesaiId, s.GirisUtc, s.CikisUtc
                FROM personel.Mesai s
                WHERE s.PersonelId = p.PersonelId AND (s.CikisUtc IS NULL OR s.CikisUtc >= @start)
                ORDER BY CASE WHEN s.CikisUtc IS NULL THEN 0 ELSE 1 END, s.GirisUtc DESC, s.MesaiId DESC
            ) m
            OUTER APPLY (
                SELECT MAX(CASE WHEN t.BitisUtc IS NULL THEN t.BaslangicUtc END) OpenBreakUtc,
                    SUM(CASE WHEN COALESCE(t.BitisUtc, @now) >= t.BaslangicUtc
                        THEN DATEDIFF_BIG(second, t.BaslangicUtc, COALESCE(t.BitisUtc, @now)) ELSE 0 END) BreakSeconds
                FROM personel.Mola t WHERE t.MesaiId = m.MesaiId AND (m.CikisUtc IS NULL OR t.BitisUtc IS NOT NULL)
            ) b WHERE p.PersonelId = @id AND p.Aktif = 1;
            """);
        Add(cmd, "@id", SqlDbType.Int, employeeId);
        Add(cmd, "@start", SqlDbType.DateTime2, today.Start);
        Add(cmd, "@dayEnd", SqlDbType.DateTime2, today.End);
        Add(cmd, "@now", SqlDbType.DateTime2, now);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) throw new ApiFailure(404, "Aktif personel bulunamadı.");
        return StaffDashboard.Create(row.GetString(0), ReadOptionalUtc(row, 1), ReadOptionalUtc(row, 2),
            ReadOptionalUtc(row, 3), row.GetInt64(4), now, row.GetInt32(5));
    }

    private static DateTime ReadUtc(SqlDataReader reader, int index) => Utc(reader.GetDateTime(index));
    private static DateTime? ReadOptionalUtc(SqlDataReader reader, int index) => reader.IsDBNull(index) ? null : ReadUtc(reader, index);
    private static SqlCommand Command(SqlConnection db, string sql) => new(sql, db) { CommandTimeout = 15 };
    private static void Add(SqlCommand cmd, string name, SqlDbType type, object value, int size = 0)
    {
        var parameter = size == 0 ? cmd.Parameters.Add(name, type) : cmd.Parameters.Add(name, type, size);
        parameter.Value = value;
    }
    private static string LoadScanSql()
    {
        using var stream = typeof(SqlStore).Assembly.GetManifestResourceStream("PersonelApi.TabletScan.sql")
            ?? throw new InvalidOperationException("Tablet okutma SQL komutu bulunamadı.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

sealed record ScanResult(string Employee, string Operation);
sealed record AdminScanner(int Id, string Username, string FullName, bool Enabled);
sealed record EmployeeRow(int Id, string EmployeeNumber, string FullName, DateOnly HireDate, bool Active, string? Username, string? Role, int PendingLeaveCount, int PendingAnnualLeaveCount, DateOnly? FirstPendingLeaveDate, bool Online,
    DateTime? ShiftStartedUtc, DateTime? BreakStartedUtc, DateOnly? LeaveStartedDate, DateOnly? LeaveReturnDate);

sealed record StaffDashboard(string FullName, string State, DateTime? StartUtc, DateTime? EndUtc,
    DateTime? BreakStartUtc, long GrossSeconds, long BreakSeconds, long NetSeconds, string[] AllowedOperations, int ShiftNumber = 0)
{
    public static StaffDashboard Create(string name, DateTime? start, DateTime? end, DateTime? pause,
        long breakSeconds, DateTime now, int shiftNumber = 0)
    {
        var gross = start.HasValue ? Math.Max(0L, (long)((end ?? now) - start.Value).TotalSeconds) : 0L;
        var breaks = Math.Clamp(breakSeconds, 0, gross);
        string state;
        string[] operations;
        if (!start.HasValue || end.HasValue) { state = "OUT"; operations = ["GIRIS"]; }
        else if (pause.HasValue) { state = "BREAK"; operations = ["MOLA_BITIR"]; }
        else { state = "WORK"; operations = ["CIKIS", "MOLA_BASLAT"]; }
        return new StaffDashboard(name, state, start, end, pause, gross, breaks, gross - breaks, operations, shiftNumber);
    }
}
