using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Musubi.Api.Modules.Auth.Data;

namespace Musubi.Api.Modules.Auth;

/// <summary>
/// SCRUM-132: cuando la verificacion en dos pasos es obligatoria. Una cuenta de administracion (rol <c>admin</c> en la
/// base o correo en <c>Admin:Emails</c>) siempre la usa: modera las cuentas y publicaciones del campus, asi que una
/// contrasena filtrada no debe bastar.
/// </summary>
internal sealed class TwoStepPolicy(IOptions<AdminOptions> admins)
{
    /// <summary>Si la cuenta esta obligada a usarla, aunque no la haya encendido.</summary>
    /// <param name="user">La cuenta.</param>
    /// <returns><c>true</c> para una cuenta de administracion.</returns>
    public bool IsMandatory(UserDocument user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Roles.Contains(UserRoles.Admin, StringComparer.Ordinal) || admins.Value.Includes(user.EmailNormalized);
    }

    /// <summary>Si el inicio de sesion de esta cuenta pide el codigo del correo.</summary>
    /// <param name="user">La cuenta.</param>
    /// <returns><c>true</c> si la encendio o si es obligatoria.</returns>
    public bool Applies(UserDocument user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.TwoStepEnabled || IsMandatory(user);
    }
}

/// <summary>
/// Contrato de M-01 para que otro modulo vuelva a pedir la contrasena antes de una operacion sensible
/// (SCRUM-132, OWASP ASVS V3.7.1): una sesion robada no basta para cambiarla.
/// </summary>
internal interface IPasswordConfirmation
{
    /// <summary>Si la contrasena es la actual de la cuenta.</summary>
    /// <param name="userId">Cuenta de la sesion.</param>
    /// <param name="password">Contrasena escrita (solo entrada).</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>true</c> si coincide; una cuenta que ya no existe da <c>false</c> con el mismo costo.</returns>
    Task<bool> MatchesAsync(string userId, string? password, CancellationToken cancellationToken);
}

/// <summary>Implementacion sobre el hash de la cuenta (PBKDF2, 02-03).</summary>
internal sealed class PasswordConfirmation(IUserRepository users, PasswordHashing passwords) : IPasswordConfirmation
{
    /// <inheritdoc />
    public async Task<bool> MatchesAsync(string userId, string? password, CancellationToken cancellationToken)
    {
        var user = string.IsNullOrEmpty(userId) ? null : await users.FindByIdAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user is null || string.IsNullOrEmpty(password))
        {
            // Mismo costo que una contrasena real: el tiempo no dice nada.
            passwords.VerifyAgainstDecoy(password);
            return false;
        }

        return passwords.Verify(user.PasswordHash, password) != PasswordCheck.Failed;
    }
}
