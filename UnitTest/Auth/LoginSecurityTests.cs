using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Musubi.Api.Modules.Auth;
using Musubi.Api.Modules.Auth.Data;
using Musubi.Api.Platform.Auth;
using Musubi.TestShared;

namespace UnitTest.Auth;

/// <summary>
/// SCRUM-131 (OWASP ASVS V2.2.1 y V2.8): el bloqueo tras 5 contrasenas equivocadas y la verificacion en dos pasos
/// por correo. El bloqueo cuenta igual exista o no la cuenta, deja fuera incluso la contrasena correcta y lo quita
/// recuperar la contrasena; con dos pasos, la contrasena correcta solo manda el codigo y el codigo abre la sesion.
/// SCRUM-132: una cuenta de administracion siempre la usa y no la puede apagar.
/// </summary>
public sealed class LoginSecurityTests
{
    private const string Password = "musubi2026";
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider time = new(Start);
    private readonly InMemoryUserRepository users = new();
    private readonly InMemoryRefreshTokenRepository tokens = new();
    private readonly RecordingEmailSender emails = new();
    private readonly PasswordHashing passwords = new();
    private readonly AdminOptions admins = new();
    private readonly LoginThrottle throttle = new(
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<LoginThrottle>.Instance);

    private readonly LoginService login;
    private readonly TwoStepSettingsService settings;
    private readonly PasswordRecoveryService recovery;

    public LoginSecurityTests()
    {
        var jwt = Options.Create(new JwtOptions
        {
            SigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
        });
        var refresh = new RefreshTokenService(tokens, jwt, time);
        var codes = new VerificationCodeService(new InMemoryVerificationCodeRepository(), emails, time);
        var sessions = new SessionIssuer(
            new InMemoryCommunityRepository(), users, new AccessTokenIssuer(jwt, time), refresh, Options.Create(admins), time);
        var revocations = new NoRevocations();
        var policy = new TwoStepPolicy(Options.Create(admins));
        login = new LoginService(users, tokens, passwords, refresh, sessions, revocations, throttle, codes, policy, time);
        settings = new TwoStepSettingsService(users, passwords, policy, time);
        recovery = new PasswordRecoveryService(users, tokens, codes, passwords, revocations, throttle, time);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<UserDocument> UserAsync(bool twoStep = false, bool admin = false)
    {
        var email = $"ana.{Guid.NewGuid():N}@uttt.edu.mx";
        var user = new UserDocument
        {
            Id = AuthIds.New(),
            CommunityId = InMemoryCommunityRepository.UtttId,
            Email = email,
            EmailNormalized = email,
            PasswordHash = passwords.Hash(Password),
            FullName = "Ana Sofía Prueba",
            Status = UserStatuses.Active,
            EmailVerifiedAt = Start.UtcDateTime,
            Roles = admin ? [UserRoles.Student, UserRoles.Admin] : [UserRoles.Student],
            TwoStepEnabled = twoStep,
            CreatedAt = Start.UtcDateTime,
            UpdatedAt = Start.UtcDateTime,
        };
        await users.TryInsertAsync(user, Ct).ConfigureAwait(false);
        return user;
    }

    private Task<Musubi.Api.Platform.Errors.Result<LoginOutcome>> LoginAsync(string email, string password = Password) =>
        login.LoginAsync(new LoginRequest(email, password), "pruebas", Ct);

    [Fact]
    public async Task FiveWrongPasswords_LockTheEmail_EvenForTheRightPassword()
    {
        var user = await UserAsync();

        for (var i = 1; i < LoginThrottle.MaxFailures; i++)
        {
            Assert.Equal("auth.invalid_credentials", (await LoginAsync(user.Email, "otra2026clave")).Error?.Code);
        }

        Assert.Equal("auth.login_locked", (await LoginAsync(user.Email, "otra2026clave")).Error?.Code);
        Assert.Equal("auth.login_locked", (await LoginAsync(user.Email)).Error?.Code);
        Assert.Equal(429, AuthErrors.LoginLocked.Status);

        // La entrada vive LockTime desde el ultimo intento fallido; mientras, sigue bloqueado.
        Assert.True(await throttle.IsLockedAsync(user.EmailNormalized, Ct));
        Assert.Equal(TimeSpan.FromMinutes(15), LoginThrottle.LockTime);
    }

    [Fact]
    public async Task AnUnknownEmail_IsLockedTheSameWay_SoLockingRevealsNothing()
    {
        var email = $"nadie.{Guid.NewGuid():N}@uttt.edu.mx";

        for (var i = 1; i < LoginThrottle.MaxFailures; i++)
        {
            Assert.Equal("auth.invalid_credentials", (await LoginAsync(email)).Error?.Code);
        }

        Assert.Equal("auth.login_locked", (await LoginAsync(email)).Error?.Code);
    }

    [Fact]
    public async Task TheRightPassword_ClearsThePreviousFailures()
    {
        var user = await UserAsync();
        for (var i = 1; i < LoginThrottle.MaxFailures; i++)
        {
            await LoginAsync(user.Email, "otra2026clave");
        }

        Assert.NotNull((await LoginAsync(user.Email)).Value?.Session);
        // Despues de entrar, otro error no bloquea: el conteo empezo de cero.
        Assert.Equal("auth.invalid_credentials", (await LoginAsync(user.Email, "otra2026clave")).Error?.Code);
    }

    [Fact]
    public async Task RecoveringThePassword_RemovesTheLock()
    {
        var user = await UserAsync();
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            await LoginAsync(user.Email, "otra2026clave");
        }

        await recovery.StartAsync(new RecoveryRequest(user.Email), Ct);
        var reset = await recovery.CompleteAsync(new RecoveryResetRequest(user.Email, emails.LastCodeFor(user.Email), "nueva2027clave"), Ct);

        Assert.Null(reset.Error);
        Assert.NotNull((await LoginAsync(user.Email, "nueva2027clave")).Value?.Session);
    }

    [Fact]
    public void TheLockKey_IsAHash_NotTheEmail()
    {
        var key = LoginThrottle.Key("ana@uttt.edu.mx");

        Assert.StartsWith(LoginThrottle.KeyPrefix, key, StringComparison.Ordinal);
        Assert.DoesNotContain("ana", key, StringComparison.Ordinal);
        Assert.Equal(LoginThrottle.KeyPrefix.Length + 64, key.Length);
    }

    [Fact]
    public async Task WithTwoStep_ThePasswordOnlySendsTheCode_AndTheCodeOpensTheSession()
    {
        var user = await UserAsync(twoStep: true);

        var first = await LoginAsync(user.Email);

        Assert.Null(first.Value?.Session);
        var challenge = first.Value?.Challenge;
        Assert.NotNull(challenge);
        Assert.True(challenge.TwoStepRequired);
        Assert.Equal(user.EmailNormalized, challenge.Email);
        Assert.Equal(Start.UtcDateTime + VerificationCodes.ResendCooldown, challenge.ResendAvailableAt);
        var mail = Assert.Single(emails.Sent);
        Assert.Contains("iniciar sesión", mail.TextBody, StringComparison.Ordinal);

        var session = await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(user.Email, emails.LastCodeFor(user.Email)), "pruebas", Ct);
        Assert.Equal(user.Id, session.Value?.User.Id);

        // Un solo uso.
        var again = await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(user.Email, emails.LastCodeFor(user.Email)), "pruebas", Ct);
        Assert.Equal("auth.invalid_code", again.Error?.Code);
    }

    [Fact]
    public async Task WithTwoStep_LoggingInAgainWithinAMinute_DoesNotSendAnotherCode()
    {
        var user = await UserAsync(twoStep: true);

        await LoginAsync(user.Email);
        await LoginAsync(user.Email);
        Assert.Single(emails.Sent);

        time.Advance(VerificationCodes.ResendCooldown);
        await LoginAsync(user.Email);
        Assert.Equal(2, emails.Sent.Count);
    }

    [Fact]
    public async Task WithTwoStep_AWrongPassword_SendsNothing()
    {
        var user = await UserAsync(twoStep: true);

        Assert.Equal("auth.invalid_credentials", (await LoginAsync(user.Email, "otra2026clave")).Error?.Code);
        Assert.Empty(emails.Sent);
    }

    [Fact]
    public async Task TwoStepCode_FiveWrongTries_BurnTheCode()
    {
        var user = await UserAsync(twoStep: true);
        await LoginAsync(user.Email);
        var right = emails.LastCodeFor(user.Email);
        var wrong = right == "000000" ? "111111" : "000000";

        for (var i = 1; i < VerificationCodes.MaxAttempts; i++)
        {
            Assert.Equal("auth.invalid_code", (await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(user.Email, wrong), null, Ct)).Error?.Code);
        }

        Assert.Equal("auth.code_attempts_exceeded", (await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(user.Email, wrong), null, Ct)).Error?.Code);
        Assert.Equal("auth.code_attempts_exceeded", (await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(user.Email, right), null, Ct)).Error?.Code);
    }

    [Fact]
    public async Task TwoStepConfirm_WithoutAPendingLogin_IsJustAnInvalidCode()
    {
        var withoutTwoStep = await UserAsync();
        var withTwoStep = await UserAsync(twoStep: true);

        Assert.Equal("auth.invalid_code", (await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(withoutTwoStep.Email, "123456"), null, Ct)).Error?.Code);
        Assert.Equal("auth.invalid_code", (await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(withTwoStep.Email, "123456"), null, Ct)).Error?.Code);
        Assert.Equal("auth.invalid_code", (await login.ConfirmTwoStepAsync(new TwoStepLoginRequest("nadie@uttt.edu.mx", "123456"), null, Ct)).Error?.Code);
        Assert.Equal("auth.invalid_code", (await login.ConfirmTwoStepAsync(new TwoStepLoginRequest("no es correo", "123456"), null, Ct)).Error?.Code);
    }

    [Fact]
    public async Task Settings_NeedTheCurrentPassword_AndTurnItOnAndOff()
    {
        var user = await UserAsync();

        Assert.False((await settings.GetAsync(user.Id, Ct)).Value?.Enabled);
        Assert.Equal("auth.wrong_password", (await settings.ChangeAsync(user.Id, new ChangeTwoStepRequest(true, "otra2026clave"), Ct)).Error?.Code);
        Assert.False((await users.FindByIdAsync(user.Id, Ct))?.TwoStepEnabled);

        Assert.True((await settings.ChangeAsync(user.Id, new ChangeTwoStepRequest(true, Password), Ct)).Value?.Enabled);
        Assert.True((await settings.GetAsync(user.Id, Ct)).Value?.Enabled);
        Assert.NotNull((await LoginAsync(user.Email)).Value?.Challenge);

        Assert.False((await settings.ChangeAsync(user.Id, new ChangeTwoStepRequest(false, Password), Ct)).Value?.Enabled);
        Assert.NotNull((await LoginAsync(user.Email)).Value?.Session);
    }

    [Fact]
    public async Task Settings_ForADeletedAccount_EndTheSession()
    {
        Assert.Equal("auth.session_expired", (await settings.GetAsync(AuthIds.New(), Ct)).Error?.Code);
        Assert.Equal("auth.session_expired", (await settings.ChangeAsync(AuthIds.New(), new ChangeTwoStepRequest(true, Password), Ct)).Error?.Code);
    }

    [Fact]
    public async Task AnAdmin_AlwaysGetsTheCode_EvenWithoutTurningItOn()
    {
        var admin = await UserAsync(admin: true);

        var first = await LoginAsync(admin.Email);

        Assert.Null(first.Value?.Session);
        Assert.NotNull(first.Value?.Challenge);
        var session = await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(admin.Email, emails.LastCodeFor(admin.Email)), "pruebas", Ct);
        Assert.Contains(UserRoles.Admin, session.Value!.User.Roles);
    }

    [Fact]
    public async Task AnEmailInAdminEmails_AlsoGetsTheCode_BeforeHavingTheRole()
    {
        var future = await UserAsync();
        admins.Emails = [future.Email.ToUpperInvariant()];

        var first = await LoginAsync(future.Email);

        Assert.NotNull(first.Value?.Challenge);
        Assert.Null(first.Value?.Session);
        var session = await login.ConfirmTwoStepAsync(new TwoStepLoginRequest(future.Email, emails.LastCodeFor(future.Email)), "pruebas", Ct);
        Assert.Contains(UserRoles.Admin, session.Value!.User.Roles);
    }

    [Fact]
    public async Task AnAdmin_SeesItOn_AndCannotTurnItOff()
    {
        var admin = await UserAsync(admin: true);

        Assert.True((await settings.GetAsync(admin.Id, Ct)).Value?.Enabled);
        // Primero la contrasena: con otra no se dice nada mas.
        Assert.Equal("auth.wrong_password", (await settings.ChangeAsync(admin.Id, new ChangeTwoStepRequest(false, "otra2026clave"), Ct)).Error?.Code);
        var off = await settings.ChangeAsync(admin.Id, new ChangeTwoStepRequest(false, Password), Ct);
        Assert.Equal("auth.two_step_required", off.Error?.Code);
        Assert.Equal(409, AuthErrors.TwoStepRequired.Status);
        Assert.NotNull((await LoginAsync(admin.Email)).Value?.Challenge);
        // Encenderla no cambia nada y no falla.
        Assert.True((await settings.ChangeAsync(admin.Id, new ChangeTwoStepRequest(true, Password), Ct)).Value?.Enabled);
    }

    private sealed class NoRevocations : IAccessTokenRevocations
    {
        public Task RevokeTokenAsync(string tokenId, DateTime expiresAt, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RevokeUserAsync(string userId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> IsRevokedAsync(string? tokenId, string? userId, long issuedAtMs, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
