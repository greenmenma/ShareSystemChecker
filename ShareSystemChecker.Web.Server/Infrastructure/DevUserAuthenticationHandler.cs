using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace ShareSystemChecker.Web.Server.Infrastructure;

/// <summary>
/// 開発専用：すべての要求を Auth:DevUser の名前で認証済みにする（Windows 認証が使えない Mac での動作確認用）。
/// Program.cs で Development 環境かつ Auth:DevUser が設定されているときだけ登録する。本番では絶対に使わない。
/// </summary>
public sealed class DevUserAuthenticationHandler(
    IOptionsMonitor<DevUserAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<DevUserAuthenticationOptions>(options, logger, encoder)
{
    public const string SchemeName = "DevUser";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (string.IsNullOrWhiteSpace(Options.UserName))
            return Task.FromResult(AuthenticateResult.Fail("Auth:DevUser が設定されていません。"));

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, Options.UserName)], SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

public sealed class DevUserAuthenticationOptions : AuthenticationSchemeOptions
{
    public string? UserName { get; set; }
}
