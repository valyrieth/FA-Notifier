using System.Net;
using System.Text.RegularExpressions;
using FaNotify.Http;
using FaNotify.Logging;
using FaNotify.Solver;
using HtmlAgilityPack;
using Microsoft.Extensions.Logging;

namespace FaNotify.FurAffinity;

internal sealed partial class FaPageClient(
    HttpClient client,
    HttpClient solverClient,
    CookieSession cookies,
    bool useFlareSolverr,
    ILogger logger)
{
    [GeneratedRegex("""<input[^>]+type=["']password["']""", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordInputPattern();

    public async Task<(HtmlDocument Document, Uri Uri)> GetDocumentAsync(Uri target, CancellationToken cancellationToken)
    {
        var (status, html, uri) = await DownloadAsync(target, cancellationToken);
        if ((html.Contains("<form", StringComparison.OrdinalIgnoreCase) && PasswordInputPattern().IsMatch(html))
            || uri.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase))
        {
            throw new SessionExpiredException("FurAffinity redirected to login. Refresh cookies.txt and restart the container.");
        }

        if (status == HttpStatusCode.Forbidden)
        {
            var reason = IsCloudflareChallenge(status, html)
                ? "FurAffinity's Cloudflare security check blocked the request. Check the User-Agent and network/IP; cookies alone cannot pass this challenge."
                : "FurAffinity denied the request. The session may be invalid, or the request may be blocked by FA's security rules.";
            throw new HttpRequestException($"FurAffinity returned HTTP 403 at {uri.Host}{uri.AbsolutePath}. {reason}");
        }

        if ((int)status is < 200 or >= 300)
        {
            throw new HttpRequestException($"FurAffinity returned HTTP {(int)status} at {uri.Host}{uri.AbsolutePath}.");
        }

        var document = new HtmlDocument();
        document.LoadHtml(html);
        return (document, uri);
    }

    private async Task<(HttpStatusCode StatusCode, string Html, Uri Uri)> DownloadAsync(
        Uri target, CancellationToken cancellationToken)
    {
        logger.FetchingPage(target.Host, target.AbsolutePath);
        using var response = await HttpRetry.SendAsync(
            async token =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, target);
                if (cookies.ClearanceUserAgent is { } userAgent)
                {
                    request.Headers.UserAgent.Clear();
                    request.Headers.UserAgent.ParseAdd(userAgent);
                }

                return await client.SendAsync(request, token);
            },
            logger,
            "Fur Affinity request",
            cancellationToken);
        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        var responseUri = response.RequestMessage?.RequestUri ?? target;
        logger.ReceivedPage((int)response.StatusCode, responseUri.Host, responseUri.AbsolutePath, html.Length);
        if (!useFlareSolverr || !IsCloudflareChallenge(response.StatusCode, html))
        {
            return (response.StatusCode, html, responseUri);
        }

        logger.SolverFallback(target.Host, target.AbsolutePath, (int)response.StatusCode);
        var solved = await FlareSolverr.FetchPageAsync(solverClient, target, cookies.Container, cancellationToken);
        cookies.ImportSolverResult(solved.Cookies, solved.UserAgent);
        logger.ReceivedPage((int)solved.StatusCode, solved.FinalUri.Host, solved.FinalUri.AbsolutePath, solved.Html.Length);
        return (solved.StatusCode, solved.Html, solved.FinalUri);
    }

    private static bool IsCloudflareChallenge(HttpStatusCode status, string html) =>
        status is HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable
        && (html.Contains("cloudflare", StringComparison.OrdinalIgnoreCase)
            || html.Contains("cf-chl-", StringComparison.OrdinalIgnoreCase)
            || html.Contains("challenge-platform", StringComparison.OrdinalIgnoreCase));
}
