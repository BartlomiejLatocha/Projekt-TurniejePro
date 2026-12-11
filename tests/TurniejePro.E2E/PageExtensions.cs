using Microsoft.Playwright;

namespace TurniejePro.E2E;

internal static class PageExtensions
{
    /// <summary>
    /// Otwiera stronę Blazora i czeka, aż obwód interaktywny się połączy. Bez tego pola formularza wypełnione na
    /// statycznym HTML są nadpisywane przez pierwszy render interaktywny i formularz wysyła puste wartości.
    /// </summary>
    public static async Task GotoInteractiveAsync(this IPage page, string url)
    {
        var negotiate = page.WaitForResponseAsync(response =>
            response.Url.Contains("/_blazor/negotiate", StringComparison.Ordinal)
            && response.Request.Method == "POST");

        await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.Load });
        await negotiate;
        await page.WaitForTimeoutAsync(1000);
    }
}
