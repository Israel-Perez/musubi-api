using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Musubi.Api.Modules.Auth;

/// <summary>
/// SCRUM-131 (OWASP ASVS V2.2.1, API2): bloqueo por intentos fallidos. Despues de <see cref="MaxFailures"/>
/// contrasenas equivocadas para un mismo correo, ese correo no puede iniciar sesion durante <see cref="LockTime"/>,
/// aunque la siguiente contrasena sea la correcta. Cuenta igual exista o no la cuenta (no revela cuales existen) y
/// vive en Redis, compartido por las 2 instancias; la llave es el SHA-256 del correo, sin datos personales.
/// Recuperar la contrasena (HU-56) lo quita. Si Redis no responde, no bloquea (RNF-15): siguen el rate limit de
/// <c>/auth</c> y el costo de PBKDF2.
/// </summary>
internal sealed partial class LoginThrottle(IDistributedCache cache, ILogger<LoginThrottle> logger)
{
    /// <summary>Intentos fallidos que bloquean el correo.</summary>
    public const int MaxFailures = 5;

    /// <summary>Prefijo de las llaves en Redis.</summary>
    public const string KeyPrefix = "auth:login-failures:";

    /// <summary>Cuanto dura el bloqueo, contado desde el ultimo intento fallido.</summary>
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);

    /// <summary>Si el correo esta bloqueado.</summary>
    /// <param name="emailNormalized">Correo normalizado.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>true</c> si ya llego a <see cref="MaxFailures"/>.</returns>
    public async Task<bool> IsLockedAsync(string emailNormalized, CancellationToken cancellationToken) =>
        await FailuresAsync(emailNormalized, cancellationToken).ConfigureAwait(false) >= MaxFailures;

    /// <summary>Anota un intento fallido.</summary>
    /// <param name="emailNormalized">Correo normalizado.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns><c>true</c> si con este intento quedo bloqueado.</returns>
    public async Task<bool> RecordFailureAsync(string emailNormalized, CancellationToken cancellationToken)
    {
        // Leer y escribir no es atomico: dos intentos al mismo tiempo pueden contar como uno. El tope sigue siendo
        // de unos pocos intentos por cada 15 minutos, que es lo que importa contra adivinar la contrasena.
        var failures = await FailuresAsync(emailNormalized, cancellationToken).ConfigureAwait(false) + 1;
        try
        {
            await cache.SetAsync(
                Key(emailNormalized),
                Encoding.UTF8.GetBytes(failures.ToString(CultureInfo.InvariantCulture)),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = LockTime },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            LogUnavailable(logger, ex);
        }

        return failures >= MaxFailures;
    }

    /// <summary>Borra los intentos (contrasena correcta o recuperada).</summary>
    /// <param name="emailNormalized">Correo normalizado.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>Tarea.</returns>
    public async Task ResetAsync(string emailNormalized, CancellationToken cancellationToken)
    {
        try
        {
            await cache.RemoveAsync(Key(emailNormalized), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            LogUnavailable(logger, ex);
        }
    }

    /// <summary>La llave de un correo: el SHA-256, nunca el correo en claro.</summary>
    /// <param name="emailNormalized">Correo normalizado.</param>
    /// <returns>La llave.</returns>
    public static string Key(string emailNormalized) =>
        KeyPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(emailNormalized)));

    private async Task<int> FailuresAsync(string emailNormalized, CancellationToken cancellationToken)
    {
        try
        {
            var stored = await cache.GetAsync(Key(emailNormalized), cancellationToken).ConfigureAwait(false);
            return stored is not null && int.TryParse(Encoding.UTF8.GetString(stored), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                ? count
                : 0;
        }
        catch (Exception ex) when (IsCacheFailure(ex))
        {
            LogUnavailable(logger, ex);
            return 0;
        }
    }

    private static bool IsCacheFailure(Exception ex) => ex is RedisException or TimeoutException;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conteo de intentos de inicio de sesion no disponible: no se bloquea")]
    private static partial void LogUnavailable(ILogger logger, Exception exception);
}
