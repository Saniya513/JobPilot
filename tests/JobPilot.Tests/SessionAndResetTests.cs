using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobPilot.Api.Dtos;
using JobPilot.Api.Services;

namespace JobPilot.Tests;

/// <summary>Refresh tokens (short access tokens that renew) and password reset by email.</summary>
public class SessionAndResetTests(JobPilotFactory factory) : IClassFixture<JobPilotFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<(HttpClient Http, string Email, AuthResponse Auth)> Register(string password = "CorrectHorse9")
    {
        var http = factory.CreateClient();
        var email = $"s-{Guid.NewGuid():N}@example.com";
        var res = await http.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, password, "Sam"));
        res.EnsureSuccessStatusCode();
        return (http, email, (await res.Content.ReadFromJsonAsync<AuthResponse>(Json))!);
    }

    private static async Task<HttpResponseMessage> Refresh(HttpClient http, string token) =>
        await http.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(token));

    [Fact]
    public async Task Access_token_is_short_lived_and_comes_with_a_refresh_token()
    {
        var (_, _, auth) = await Register();
        Assert.InRange(auth.ExpiresAt - DateTime.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(16));
        Assert.False(string.IsNullOrEmpty(auth.RefreshToken));
        Assert.Equal(factory.Clock.Now.UtcDateTime.AddDays(30), auth.RefreshTokenExpiresAt);
    }

    [Fact]
    public async Task Refresh_gives_a_new_pair_and_the_old_refresh_token_stops_working()
    {
        var (http, _, auth) = await Register();

        var res = await Refresh(http, auth.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var next = (await res.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        Assert.NotEqual(auth.RefreshToken, next.RefreshToken);

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", next.Token);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/auth/me")).StatusCode);

        // Each refresh token works once.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(http, auth.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Reusing_an_old_refresh_token_signs_the_user_out_everywhere()
    {
        var (http, _, auth) = await Register();
        var next = (await (await Refresh(http, auth.RefreshToken)).Content.ReadFromJsonAsync<AuthResponse>(Json))!;

        // Someone replays the stolen, already-used token...
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(http, auth.RefreshToken)).StatusCode);
        // ...so the legitimate newer token is revoked too.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(http, next.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Refresh_tokens_expire_and_logout_revokes_them()
    {
        var (http, _, first) = await Register();
        var (_, _, second) = await Register();

        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(first.RefreshToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(http, first.RefreshToken)).StatusCode);

        var saved = factory.Clock.Now;
        try
        {
            factory.Clock.Now = saved.AddDays(31);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(http, second.RefreshToken)).StatusCode);
        }
        finally { factory.Clock.Now = saved; }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(http, "made-up-token")).StatusCode);
    }

    [Fact]
    public async Task Only_hashes_of_tokens_are_stored()
    {
        var (_, _, auth) = await Register();
        var hashes = factory.WithDb(db => db.RefreshTokens.Select(t => t.TokenHash).ToList());
        Assert.DoesNotContain(auth.RefreshToken, hashes);
        Assert.Contains(SecureToken.Hash(auth.RefreshToken), hashes);
    }

    private string ResetTokenFromEmailTo(string email)
    {
        EmailMessage message;
        lock (factory.Emails.Sent) message = factory.Emails.Sent.Last(m => m.To == email);
        return Regex.Match(message.Body, "#reset-password=([A-Za-z0-9_-]+)").Groups[1].Value;
    }

    [Fact]
    public async Task Forgot_password_answers_the_same_for_unknown_emails_and_sends_nothing()
    {
        var http = factory.CreateClient();
        var email = $"nobody-{Guid.NewGuid():N}@example.com";
        var res = await http.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest(email));
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        lock (factory.Emails.Sent) Assert.DoesNotContain(factory.Emails.Sent, m => m.To == email);
    }

    [Fact]
    public async Task Reset_link_sets_a_new_password_once_and_ends_old_sessions()
    {
        var (http, email, auth) = await Register("OldPassword1");

        Assert.Equal(HttpStatusCode.Accepted, (await http.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest(email.ToUpperInvariant()))).StatusCode);
        var token = ResetTokenFromEmailTo(email);
        Assert.NotEmpty(token);

        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(token, "NewPassword2"))).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "OldPassword1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "NewPassword2"))).StatusCode);
        // Sessions from before the reset are over, and the link can't be used twice.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(http, auth.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(token, "Another3pass"))).StatusCode);
    }

    [Fact]
    public async Task Reset_links_expire_after_an_hour_and_only_the_newest_works()
    {
        var (http, email, _) = await Register();
        await http.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest(email));
        var first = ResetTokenFromEmailTo(email);
        await http.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest(email));
        var second = ResetTokenFromEmailTo(email);

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(first, "NewPassword2"))).StatusCode);

        var saved = factory.Clock.Now;
        try
        {
            factory.Clock.Now = saved.AddMinutes(61);
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(second, "NewPassword2"))).StatusCode);
        }
        finally { factory.Clock.Now = saved; }
    }

    [Fact]
    public async Task Reset_requires_a_strong_enough_password()
    {
        var http = factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest("x", "short"))).StatusCode);
    }
}
