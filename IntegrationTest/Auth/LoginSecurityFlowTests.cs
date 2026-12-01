using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace IntegrationTest.Auth;

/// <summary>
/// SCRUM-131 por HTTP: el bloqueo tras 5 contrasenas equivocadas (<c>auth.login_locked</c>) y la verificacion en dos
/// pasos: encenderla en "Privacidad" con la contrasena, iniciar sesion (202 y el codigo al correo), entrar con el
/// codigo y apagarla.
/// </summary>
public sealed class LoginSecurityFlowTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private readonly AuthFlow flow = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(string Email, HttpClient Client)> SignedInAsync()
    {
        // El JWT se emite con el reloj de la fabrica y JwtBearer lo valida con la hora real.
        var behind = DateTimeOffset.UtcNow - factory.Clock.Now;
        if (behind > TimeSpan.Zero)
        {
            factory.Clock.Advance(behind);
        }

        var email = await flow.RegisterActiveAsync().ConfigureAwait(false);
        var login = await AuthFlow.JsonAsync(await flow.LoginAsync(email).ConfigureAwait(false)).ConfigureAwait(false);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("accessToken").GetString());
        return (email, client);
    }

    private static Task<HttpResponseMessage> SetTwoStepAsync(HttpClient client, bool enabled, string password = AuthFlow.Password) =>
        client.PutAsJsonAsync(new Uri("/api/v1/account/two-step", UriKind.Relative), new { enabled, password }, Ct);

    [Fact]
    public async Task FiveWrongPasswords_LockTheLogin_ThenRecoveringThePasswordOpensIt()
    {
        var email = await flow.RegisterActiveAsync();
        for (var i = 1; i < 5; i++)
        {
            await AuthFlow.AssertCodeAsync(await flow.LoginAsync(email, "otra2026clave"), HttpStatusCode.Unauthorized, "auth.invalid_credentials");
        }

        await AuthFlow.AssertCodeAsync(await flow.LoginAsync(email, "otra2026clave"), HttpStatusCode.TooManyRequests, "auth.login_locked");
        await AuthFlow.AssertCodeAsync(await flow.LoginAsync(email), HttpStatusCode.TooManyRequests, "auth.login_locked");

        Assert.Equal(HttpStatusCode.Accepted, (await flow.PostAsync("/api/v1/auth/password/forgot", new { email })).StatusCode);
        var reset = await flow.PostAsync("/api/v1/auth/password/reset", new { email, code = factory.Emails.LastCodeFor(email), newPassword = "nueva2027clave" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await flow.LoginAsync(email, "nueva2027clave")).StatusCode);
    }

    [Fact]
    public async Task AnUnknownEmail_GetsLockedJustTheSame()
    {
        var email = AuthFlow.NewEmail();
        for (var i = 1; i < 5; i++)
        {
            await AuthFlow.AssertCodeAsync(await flow.LoginAsync(email), HttpStatusCode.Unauthorized, "auth.invalid_credentials");
        }

        await AuthFlow.AssertCodeAsync(await flow.LoginAsync(email), HttpStatusCode.TooManyRequests, "auth.login_locked");
    }

    [Fact]
    public async Task TwoStep_TurnOn_LoginWithTheCode_TurnOff()
    {
        var (email, client) = await SignedInAsync();
        var status = await client.GetAsync(new Uri("/api/v1/account/two-step", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.False((await AuthFlow.JsonAsync(status)).GetProperty("enabled").GetBoolean());

        await AuthFlow.AssertCodeAsync(await SetTwoStepAsync(client, enabled: true, "otra2026clave"), HttpStatusCode.BadRequest, "auth.wrong_password");
        var on = await SetTwoStepAsync(client, enabled: true);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True((await AuthFlow.JsonAsync(on)).GetProperty("enabled").GetBoolean());

        // Primer paso: 202, sin tokens, y el codigo llega al correo.
        var challenge = await flow.LoginAsync(email);
        Assert.Equal(HttpStatusCode.Accepted, challenge.StatusCode);
        var body = await AuthFlow.JsonAsync(challenge);
        Assert.True(body.GetProperty("twoStepRequired").GetBoolean());
        Assert.Equal(email, body.GetProperty("email").GetString());
        Assert.False(body.TryGetProperty("accessToken", out _));

        await AuthFlow.AssertCodeAsync(
            await flow.PostAsync("/api/v1/auth/login/two-step", new { email, code = "000000" == factory.Emails.LastCodeFor(email) ? "111111" : "000000" }),
            HttpStatusCode.BadRequest,
            "auth.invalid_code");
        var session = await flow.PostAsync("/api/v1/auth/login/two-step", new { email, code = factory.Emails.LastCodeFor(email) });
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.False(string.IsNullOrEmpty((await AuthFlow.JsonAsync(session)).GetProperty("accessToken").GetString()));

        Assert.Equal(HttpStatusCode.OK, (await SetTwoStepAsync(client, enabled: false)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await flow.LoginAsync(email)).StatusCode);
    }

    [Fact]
    public async Task TwoStepConfirm_WithoutAPendingLogin_IsAnInvalidCode()
    {
        var email = await flow.RegisterActiveAsync();

        await AuthFlow.AssertCodeAsync(
            await flow.PostAsync("/api/v1/auth/login/two-step", new { email, code = "123456" }), HttpStatusCode.BadRequest, "auth.invalid_code");
        await AuthFlow.AssertCodeAsync(
            await flow.PostAsync("/api/v1/auth/login/two-step", new { email, code = "12ab" }), HttpStatusCode.BadRequest, "validation.failed");
    }

    [Fact]
    public async Task AnAdmin_AlwaysNeedsTheCode_AndCannotTurnItOff()
    {
        // SCRUM-132: el correo de Admin:Emails recibe el rol y, desde ahi, siempre el codigo.
        var email = AuthFlow.NewEmail();
        using var configured = factory.WithWebHostBuilder(b => b.UseSetting("Admin:Emails:0", email));
        using var anonymous = configured.CreateClient();
        await anonymous.PostAsJsonAsync(
            new Uri("/api/v1/auth/register", UriKind.Relative),
            new { email, fullName = "Equipo Musubi", password = AuthFlow.Password, acceptTerms = true, acceptPrivacy = true },
            Ct);
        await anonymous.PostAsJsonAsync(new Uri("/api/v1/auth/verification/confirm", UriKind.Relative), new { email, code = factory.Emails.LastCodeFor(email) }, Ct);

        var login = await anonymous.PostAsJsonAsync(new Uri("/api/v1/auth/login", UriKind.Relative), new { email, password = AuthFlow.Password }, Ct);
        var session = await anonymous.PostAsJsonAsync(
            new Uri("/api/v1/auth/login/two-step", UriKind.Relative), new { email, code = factory.Emails.LastCodeFor(email) }, Ct);
        var body = await AuthFlow.JsonAsync(session);
        using var admin = configured.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        var status = await AuthFlow.JsonAsync(await admin.GetAsync(new Uri("/api/v1/account/two-step", UriKind.Relative), Ct));
        var off = await SetTwoStepAsync(admin, enabled: false);

        Assert.Equal(HttpStatusCode.Accepted, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.Contains("admin", body.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.True(status.GetProperty("enabled").GetBoolean());
        await AuthFlow.AssertCodeAsync(off, HttpStatusCode.Conflict, "auth.two_step_required");
    }
}
