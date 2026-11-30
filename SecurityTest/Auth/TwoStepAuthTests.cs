using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Musubi.Api.Platform.Auth;
using Musubi.Api.Platform.Hosting;

namespace SecurityTest.Auth;

/// <summary>
/// SCRUM-131 (OWASP API1 y API2): la verificacion en dos pasos de mi cuenta. Sin sesion es 401; con sesion solo se ve
/// y se cambia la de la cuenta del token (la ruta no lleva id y un <c>userId</c> en el cuerpo no cambia nada), y
/// cambiarla pide la contrasena. Production detras de CloudFront: cada peticion trae su IP para no tocar el rate
/// limit de <c>/auth</c>, que se prueba aparte.
/// </summary>
public sealed class TwoStepAuthTests(AuthRoutesApiFactory factory) : IClassFixture<AuthRoutesApiFactory>
{
    private const string Path = "/api/v1/account/two-step";
    private static int nextViewer;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewViewer() => $"198.19.{Interlocked.Increment(ref nextViewer) / 250}.{(nextViewer % 250) + 1}:44321";

    /// <summary>Un token valido de una cuenta que no existe: no hay de quien leer ni cambiar nada.</summary>
    private string GhostToken() =>
        factory.Services.GetRequiredService<AccessTokenIssuer>().Issue("6716a0000000000000000099", "000000000000000000000001", ["student"]).Token;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, string? bearer = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add(CloudFrontForwardedHeaders.ViewerAddressHeader, NewViewer());
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await client.SendAsync(request, Ct).ConfigureAwait(false);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct).ConfigureAwait(false)).RootElement.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;

    [Fact]
    public async Task WithoutSession_ReadAndChange_Are401()
    {
        using var read = await SendAsync(HttpMethod.Get, Path);
        using var change = await SendAsync(HttpMethod.Put, Path, new { enabled = false, password = "musubi2026" });

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
    }

    [Fact]
    public async Task OnlyTheTokensAccount_AndThereIsNoRouteWithAnId()
    {
        var token = GhostToken();

        using var read = await SendAsync(HttpMethod.Get, Path, bearer: token);
        using var change = await SendAsync(
            HttpMethod.Put, Path, new { enabled = false, password = "musubi2026", userId = "6716a0000000000000000001" }, token);
        using var byId = await SendAsync(HttpMethod.Get, "/api/v1/account/6716a0000000000000000001/two-step", bearer: token);

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal("auth.session_expired", await CodeAsync(read));
        Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byId.StatusCode);
    }

    [Fact]
    public async Task ChangeWithoutPasswordOrState_IsAValidationError()
    {
        var token = GhostToken();

        using var missingPassword = await SendAsync(HttpMethod.Put, Path, new { enabled = false }, token);
        using var missingState = await SendAsync(HttpMethod.Put, Path, new { password = "musubi2026" }, token);

        Assert.Equal(HttpStatusCode.BadRequest, missingPassword.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingState.StatusCode);
    }
}
