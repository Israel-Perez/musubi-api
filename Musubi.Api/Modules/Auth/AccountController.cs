using System.Threading;
using System.Threading.Tasks;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Musubi.Api.Platform.Auth;
using Musubi.Api.Platform.Errors;

namespace Musubi.Api.Modules.Auth;

/// <summary>
/// La cuenta de quien tiene la sesion (HU-46). Con sesion y con el rate limit de auth: pedir la
/// contrasena no debe servir para adivinarla. Fila canonica en docs/endpoints.md.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/account")]
[Authorize]
[EnableRateLimiting(AuthPlatformServiceCollectionExtensions.AuthRateLimit)]
public sealed class AccountController : ControllerBase
{
    private AccountDeletionService deletion => HttpContext.RequestServices.GetRequiredService<AccountDeletionService>();

    private TwoStepSettingsService twoStep => HttpContext.RequestServices.GetRequiredService<TwoStepSettingsService>();

    private string userId => User.FindFirst(MusubiClaims.Subject)?.Value ?? string.Empty;

    /// <summary>Elimina la cuenta y sus datos (HU-46). Solo la del token: la ruta no lleva id (OWASP API1).</summary>
    /// <param name="request">Contrasena actual.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>204.</returns>
    [HttpPost("delete")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Delete(DeleteAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await deletion.DeleteAsync(userId, request, cancellationToken).ConfigureAwait(false);
        return result.Error is { } error ? this.Problem(error) : NoContent();
    }

    /// <summary>Si mi cuenta usa la verificacion en dos pasos (SCRUM-131).</summary>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El estado.</returns>
    [HttpGet("two-step")]
    [ProducesResponseType<TwoStepStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> TwoStep(CancellationToken cancellationToken) =>
        this.Respond(await twoStep.GetAsync(userId, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);

    /// <summary>Enciende o apaga la verificacion en dos pasos con la contrasena actual (SCRUM-131).</summary>
    /// <param name="request">Estado nuevo y contrasena.</param>
    /// <param name="cancellationToken">Cancelacion.</param>
    /// <returns>El estado nuevo.</returns>
    [HttpPut("two-step")]
    [ProducesResponseType<TwoStepStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ChangeTwoStep(ChangeTwoStepRequest request, CancellationToken cancellationToken) =>
        this.Respond(await twoStep.ChangeAsync(userId, request, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
}
