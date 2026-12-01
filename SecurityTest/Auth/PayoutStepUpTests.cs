using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Musubi.Api.Modules.Auth;
using Musubi.Api.Modules.Auth.Data;
using Musubi.Api.Platform.Auth;
using Musubi.Api.Platform.Hosting;

namespace SecurityTest.Auth;

/// <summary>
/// HU-55 y SCRUM-132 (OWASP ASVS V3.7.1): la CLABE donde se reciben los pagos solo cambia con la contrasena actual, asi
/// que una sesion robada no desvia las transferencias. En Production sin <c>Payments:EncryptionKey</c> no se guarda
/// ninguna (RNF-15). La ruta lleva el rate limit de <c>/auth</c>: cada peticion llega de otra IP de CloudFront para que
/// el limite no tape lo que se prueba (el limite se prueba en <c>AuthRoutesSecurityTests</c>).
/// </summary>
public sealed class PayoutStepUpTests(AuthRoutesApiFactory factory) : IClassFixture<AuthRoutesApiFactory>
{
    private const string Path = "/api/v1/payouts/account";
    private const string Password = "musubi2026";

    // PBKDF2 es lento a proposito: un solo hash para todas las cuentas.
    private static readonly string PasswordHash = new PasswordHashing().Hash(Password);
    private static int nextViewer;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewViewer() => $"198.20.{Interlocked.Increment(ref nextViewer) / 250}.{(nextViewer % 250) + 1}:44321";

    private async Task<string> TokenForNewMemberAsync()
    {
        var id = AuthIds.New();
        Assert.True(await factory.Services.GetRequiredService<IUserRepository>().TryInsertAsync(
            new UserDocument
            {
                Id = id,
                CommunityId = InMemoryCommunityRepository.UtttId,
                Email = $"diego.{id}@uttt.edu.mx",
                EmailNormalized = $"diego.{id}@uttt.edu.mx",
                PasswordHash = PasswordHash,
                FullName = "Diego Hernández",
                Status = UserStatuses.Active,
                EmailVerifiedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
            },
            Ct).ConfigureAwait(false));
        return factory.Services.GetRequiredService<AccessTokenIssuer>().Issue(id, InMemoryCommunityRepository.UtttId, ["student"]).Token;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string token, object? body = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(Path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add(CloudFrontForwardedHeaders.ViewerAddressHeader, NewViewer());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, Ct).ConfigureAwait(false);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("code").GetString();
    }

    [Fact]
    public async Task AStolenSession_CannotChangeTheClabe_WithoutThePassword()
    {
        var token = await TokenForNewMemberAsync();

        var none = await SendAsync(HttpMethod.Put, token, new { holderName = "Diego Hernández", clabe = "012180015488214829" });
        var wrong = await SendAsync(HttpMethod.Put, token, new { holderName = "Diego Hernández", clabe = "012180015488214829", password = "otra2026clave" });

        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal("validation.failed", await CodeAsync(none));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        // La contrasena va primero: ni siquiera dice que en este ambiente no se guardan cuentas.
        Assert.Equal("auth.wrong_password", await CodeAsync(wrong));
    }

    [Fact]
    public async Task WithoutTheEncryptionKey_NoClabeIsStored_EvenWithThePassword()
    {
        var token = await TokenForNewMemberAsync();

        var saved = await SendAsync(HttpMethod.Put, token, new { holderName = "Diego Hernández", clabe = "012180015488214829", password = Password });
        using var status = JsonDocument.Parse(await (await SendAsync(HttpMethod.Get, token)).Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, saved.StatusCode);
        Assert.Equal("payouts.unavailable", await CodeAsync(saved));
        Assert.False(status.RootElement.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.RootElement.GetProperty("account").ValueKind);
    }

    [Fact]
    public async Task ManyWrongPasswords_HitTheAuthRateLimit()
    {
        // Desde la misma IP: el limite de /auth corta antes de que alguien pruebe muchas contrasenas.
        var token = await TokenForNewMemberAsync();
        var viewer = NewViewer();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
        {
            using var client = factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(Path, UriKind.Relative))
            {
                Content = JsonContent.Create(new { holderName = "Diego Hernández", clabe = "012180015488214829", password = $"intento{i}clave" }),
            };
            request.Headers.Add(CloudFrontForwardedHeaders.ViewerAddressHeader, viewer);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            codes.Add((await client.SendAsync(request, Ct)).StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        Assert.DoesNotContain(HttpStatusCode.OK, codes);
    }
}
