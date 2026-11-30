using System;
using System.Threading;
using System.Threading.Tasks;
using Musubi.Api.Modules.Auth.Data;
using Musubi.Api.Platform.Errors;

namespace Musubi.Api.Modules.Auth;

/// <summary>
/// SCRUM-131 (OWASP ASVS V2.8, MASVS-AUTH-2): la verificacion en dos pasos de mi cuenta, en "Privacidad y
/// seguridad" de la app. Es opcional; cambiarla pide la contrasena actual, asi una sesion robada no puede apagarla.
/// Solo la cuenta del token (la ruta no lleva id, OWASP API1).
/// </summary>
internal sealed class TwoStepSettingsService(IUserRepository users, PasswordHashing passwords, TimeProvider time)
{
    /// <summary>Si mi cuenta la usa.</summary>
    /// <param name="userId">Usuario de la sesion.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El estado, o <c>auth.session_expired</c> si la cuenta ya no existe.</returns>
    public async Task<Result<TwoStepStatus>> GetAsync(string userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId, cancellationToken).ConfigureAwait(false);
        return user is null ? AuthErrors.SessionExpired : Result<TwoStepStatus>.Ok(new TwoStepStatus(user.TwoStepEnabled));
    }

    /// <summary>La enciende o la apaga con la contrasena actual.</summary>
    /// <param name="userId">Usuario de la sesion.</param>
    /// <param name="request">Estado nuevo y contrasena.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El estado nuevo, o <c>auth.wrong_password</c>.</returns>
    public async Task<Result<TwoStepStatus>> ChangeAsync(string userId, ChangeTwoStepRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await users.FindByIdAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return AuthErrors.SessionExpired;
        }

        if (passwords.Verify(user.PasswordHash, request.Password) == PasswordCheck.Failed)
        {
            return AuthErrors.WrongPassword;
        }

        var enabled = request.Enabled == true;
        if (user.TwoStepEnabled != enabled)
        {
            await users.SetTwoStepAsync(user.Id, enabled, time.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
        }

        return Result<TwoStepStatus>.Ok(new TwoStepStatus(enabled));
    }
}
