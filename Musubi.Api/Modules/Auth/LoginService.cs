using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.IdentityModel.JsonWebTokens;
using Musubi.Api.Modules.Auth.Data;
using Musubi.Api.Platform.Auth;
using Musubi.Api.Platform.Errors;

namespace Musubi.Api.Modules.Auth;

/// <summary>Primer paso del inicio de sesion: la sesion, o el aviso de que falta el codigo (SCRUM-131).</summary>
/// <param name="Session">La sesion, si la cuenta no usa la verificacion en dos pasos.</param>
/// <param name="Challenge">El aviso del codigo enviado, si la usa.</param>
internal sealed record LoginOutcome(SessionResponse? Session, TwoStepChallengeResponse? Challenge);

/// <summary>
/// Iniciar y cerrar sesion (HU-02): login con correo y contrasena, renovacion con el refresh token
/// (sesion siempre viva salvo logout, L-16g) y logout que revoca la sesion del dispositivo (L-10).
/// SCRUM-131: bloqueo tras 5 contrasenas equivocadas (<see cref="LoginThrottle"/>) y, si la persona lo encendio,
/// un codigo de 6 digitos al correo antes de abrir la sesion. SCRUM-132: una cuenta de administracion siempre lo pide
/// (<see cref="TwoStepPolicy"/>).
/// </summary>
internal sealed class LoginService(
    IUserRepository users,
    IRefreshTokenRepository tokens,
    PasswordHashing passwords,
    RefreshTokenService refreshTokens,
    SessionIssuer sessions,
    IAccessTokenRevocations revocations,
    LoginThrottle throttle,
    VerificationCodeService codes,
    TwoStepPolicy twoStep,
    TimeProvider time)
{
    /// <summary>Inicia sesion. El error no revela si el correo existe (OWASP API2).</summary>
    /// <param name="request">Correo y contrasena.</param>
    /// <param name="userAgent">User-Agent del cliente.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>La sesion o el aviso del segundo paso, o el error del catalogo.</returns>
    public async Task<Result<LoginOutcome>> LoginAsync(LoginRequest request, string? userAgent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!EmailAddresses.TryNormalize(request.Email, out var normalized))
        {
            passwords.VerifyAgainstDecoy(request.Password);
            return AuthErrors.InvalidCredentials;
        }

        var email = normalized.Address;
        if (await throttle.IsLockedAsync(email, cancellationToken).ConfigureAwait(false))
        {
            // Ni siquiera se revisa la contrasena: bloqueado igual exista o no la cuenta.
            return AuthErrors.LoginLocked;
        }

        var user = await users.FindByEmailAsync(email, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            // Mismo costo que una contrasena real: el tiempo de respuesta no delata si el correo existe.
            passwords.VerifyAgainstDecoy(request.Password);
            return await FailedAsync(email, cancellationToken).ConfigureAwait(false);
        }

        var check = passwords.Verify(user.PasswordHash, request.Password);
        if (check == PasswordCheck.Failed)
        {
            return await FailedAsync(email, cancellationToken).ConfigureAwait(false);
        }

        await throttle.ResetAsync(email, cancellationToken).ConfigureAwait(false);

        // Solo despues de una contrasena correcta se dice por que no puede entrar.
        if (user.Status == UserStatuses.PendingVerification)
        {
            return AuthErrors.EmailNotVerified;
        }

        if (user.Status == UserStatuses.Suspended)
        {
            return AuthErrors.AccountSuspended;
        }

        if (check == PasswordCheck.SuccessRehashNeeded)
        {
            await users.UpdatePasswordHashAsync(user.Id, passwords.Hash(request.Password), Now(), cancellationToken).ConfigureAwait(false);
        }

        if (twoStep.Applies(user))
        {
            // Un codigo por minuto como maximo: volver a escribir la contrasena dentro de la espera no manda otro.
            var now = Now();
            if (await codes.CanSendAsync(user.Id, VerificationPurposes.LoginTwoStep, cancellationToken).ConfigureAwait(false))
            {
                await codes.SendAsync(user, VerificationPurposes.LoginTwoStep, cancellationToken).ConfigureAwait(false);
            }

            return Result<LoginOutcome>.Ok(new LoginOutcome(
                null,
                new TwoStepChallengeResponse(true, user.EmailNormalized, now + VerificationCodes.ResendCooldown)));
        }

        return Result<LoginOutcome>.Ok(new LoginOutcome(await sessions.StartAsync(user, userAgent, cancellationToken).ConfigureAwait(false), null));
    }

    /// <summary>Segundo paso (SCRUM-131): el codigo que llego al correo abre la sesion.</summary>
    /// <param name="request">Correo y codigo.</param>
    /// <param name="userAgent">User-Agent del cliente.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>La sesion, o <c>auth.invalid_code</c>, <c>auth.code_attempts_exceeded</c> o <c>auth.login_locked</c>.</returns>
    public async Task<Result<SessionResponse>> ConfirmTwoStepAsync(TwoStepLoginRequest request, string? userAgent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!EmailAddresses.TryNormalize(request.Email, out var normalized))
        {
            return AuthErrors.InvalidCode;
        }

        if (await throttle.IsLockedAsync(normalized.Address, cancellationToken).ConfigureAwait(false))
        {
            return AuthErrors.LoginLocked;
        }

        // El codigo solo existe si alguien acaba de dar la contrasena correcta: sin el, nada que adivinar.
        var user = await users.FindByEmailAsync(normalized.Address, cancellationToken).ConfigureAwait(false);
        if (user is null || !twoStep.Applies(user) || user.Status != UserStatuses.Active)
        {
            return AuthErrors.InvalidCode;
        }

        if (await codes.VerifyAsync(user.Id, VerificationPurposes.LoginTwoStep, request.Code, cancellationToken).ConfigureAwait(false) is { } error)
        {
            return error;
        }

        return Result<SessionResponse>.Ok(await sessions.StartAsync(user, userAgent, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Renueva la sesion: rota el refresh token y emite un access token nuevo.</summary>
    /// <param name="request">Refresh token vigente.</param>
    /// <param name="userAgent">User-Agent del cliente.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>La sesion renovada, o <c>auth.session_expired</c>.</returns>
    public async Task<Result<SessionResponse>> RefreshAsync(RefreshRequest request, string? userAgent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rotation = await refreshTokens.RotateAsync(request.RefreshToken, userAgent, cancellationToken).ConfigureAwait(false);
        if (rotation is { Status: RotationStatus.ReuseDetected, UserId: { } robbed })
        {
            // Un refresh token robado: ademas de su familia, se apagan los access tokens que ya circulan.
            await revocations.RevokeUserAsync(robbed, cancellationToken).ConfigureAwait(false);
            return AuthErrors.SessionExpired;
        }

        if (rotation.Status != RotationStatus.Rotated || rotation.UserId is null || rotation.Next is null)
        {
            return AuthErrors.SessionExpired;
        }

        var user = await users.FindByIdAsync(rotation.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null || user.Status != UserStatuses.Active)
        {
            // Cuenta borrada o suspendida: la sesion no sigue aunque el token fuera valido.
            await tokens.RevokeFamilyAsync(rotation.Next.FamilyId, Now(), cancellationToken).ConfigureAwait(false);
            return AuthErrors.SessionExpired;
        }

        return Result<SessionResponse>.Ok(await sessions.BuildAsync(user, rotation.Next, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Cierra la sesion de este dispositivo. Idempotente: un token desconocido no es error.</summary>
    /// <param name="request">Refresh token de la sesion.</param>
    /// <param name="caller">Quien llama; si trae un access token vigente, tambien se revoca.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Tarea.</returns>
    public async Task LogoutAsync(LogoutRequest request, ClaimsPrincipal caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);
        await refreshTokens.RevokeAsync(request.RefreshToken, cancellationToken).ConfigureAwait(false);

        // Con el access token vigente en la peticion, ese tambien deja de servir de inmediato (SCRUM-120).
        if (caller.FindFirst(JwtRegisteredClaimNames.Jti)?.Value is { Length: > 0 } tokenId
            && AccessTokenClaims.ExpiresAt(caller) is { } expiresAt)
        {
            await revocations.RevokeTokenAsync(tokenId, expiresAt, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Result<LoginOutcome>> FailedAsync(string email, CancellationToken cancellationToken) =>
        await throttle.RecordFailureAsync(email, cancellationToken).ConfigureAwait(false)
            ? AuthErrors.LoginLocked
            : AuthErrors.InvalidCredentials;

    private DateTime Now() => time.GetUtcNow().UtcDateTime;
}
