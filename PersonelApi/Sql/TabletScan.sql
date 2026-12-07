SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @QrId bigint, @PersonelId int, @Islem varchar(15), @SonUtc datetime2(3);
    DECLARE @KullanilmaUtc datetime2(3), @Simdi datetime2(3), @AdSoyad nvarchar(150);
    DECLARE @CihazId int, @CihazAktif bit, @MesaiId bigint, @MolaId bigint;
    DECLARE @MesaiGirisUtc datetime2(3), @MolaBaslangicUtc datetime2(3);

    SELECT @CihazId = CihazId, @CihazAktif = Aktif
    FROM personel.OkutmaCihazi WITH (HOLDLOCK)
    WHERE AnahtarOzeti = @CihazAnahtarOzeti AND CihazTuru = 'TABLET';

    IF @CihazId IS NULL OR @CihazAktif = 0
        THROW 51120, N'Tablet okutucu yetkili değil.', 1;

    SELECT @QrId = QrOturumId, @PersonelId = PersonelId, @Islem = IslemTuru,
           @SonUtc = DATEADD(SECOND, 5, OlusturmaUtc), @KullanilmaUtc = KullanilmaUtc
    FROM personel.QrOturumu WITH (UPDLOCK, HOLDLOCK)
    WHERE KodOzeti = @KodOzeti;

    IF @QrId IS NULL
        THROW 51111, N'QR kodu bu veritabanında bulunamadı.', 1;
    IF @KullanilmaUtc IS NOT NULL
        THROW 51112, N'Bu QR kodu daha önce kullanıldı.', 1;

    SELECT @AdSoyad = AdSoyad FROM personel.Personel WITH (UPDLOCK, HOLDLOCK)
    WHERE PersonelId = @PersonelId AND Aktif = 1;

    IF @AdSoyad IS NULL
        THROW 51113, N'Personel kaydı aktif değil.', 1;

    SELECT @MesaiId = MesaiId, @MesaiGirisUtc = GirisUtc
    FROM personel.Mesai WITH (UPDLOCK, HOLDLOCK)
    WHERE PersonelId = @PersonelId AND CikisUtc IS NULL;

    IF @Islem = 'GIRIS' AND @MesaiId IS NOT NULL
        THROW 51114, N'Personelin açık mesai kaydı var.', 1;
    IF @Islem <> 'GIRIS' AND @MesaiId IS NULL
        THROW 51115, N'Personelin açık mesai kaydı bulunamadı.', 1;

    IF @MesaiId IS NOT NULL
        SELECT @MolaId = MolaId, @MolaBaslangicUtc = BaslangicUtc
        FROM personel.Mola WITH (UPDLOCK, HOLDLOCK)
        WHERE MesaiId = @MesaiId AND BitisUtc IS NULL;

    IF @Islem = 'MOLA_BASLAT' AND @MolaId IS NOT NULL
        THROW 51116, N'Personelin açık mola kaydı var.', 1;
    IF @Islem = 'MOLA_BITIR' AND @MolaId IS NULL
        THROW 51117, N'Personelin açık mola kaydı bulunamadı.', 1;
    IF @Islem = 'CIKIS' AND @MolaId IS NOT NULL
        THROW 51118, N'Çıkış kaydından önce açık molayı bitirin.', 1;

    SET @Simdi = SYSUTCDATETIME();
    IF @SonUtc <= @Simdi
        THROW 51121, N'QR kodunun süresi doldu. Yeni kodu okutun.', 1;
    IF (@Islem = 'CIKIS' AND @Simdi <= @MesaiGirisUtc)
       OR (@Islem = 'MOLA_BASLAT' AND @Simdi < @MesaiGirisUtc)
       OR (@Islem = 'MOLA_BITIR' AND @Simdi <= @MolaBaslangicUtc)
        THROW 51122, N'İşlem saati açık kayıtla uyuşmuyor.', 1;

    IF @Islem = 'GIRIS'
        INSERT INTO personel.Mesai (PersonelId, GirisUtc, GirisCihazId)
        VALUES (@PersonelId, @Simdi, @CihazId);
    ELSE IF @Islem = 'CIKIS'
        UPDATE personel.Mesai SET CikisUtc = @Simdi, CikisCihazId = @CihazId WHERE MesaiId = @MesaiId;
    ELSE IF @Islem = 'MOLA_BASLAT'
        INSERT INTO personel.Mola (MesaiId, BaslangicUtc, BaslatanCihazId)
        VALUES (@MesaiId, @Simdi, @CihazId);
    ELSE IF @Islem = 'MOLA_BITIR'
        UPDATE personel.Mola SET BitisUtc = @Simdi, BitirenCihazId = @CihazId WHERE MolaId = @MolaId;
    ELSE
        THROW 51123, N'QR işlem türü tanınmadı.', 1;

    UPDATE personel.QrOturumu SET KullanilmaUtc = @Simdi, KullanilanCihazId = @CihazId
    WHERE QrOturumId = @QrId;

    COMMIT TRANSACTION;
    SELECT @AdSoyad, @Islem;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;