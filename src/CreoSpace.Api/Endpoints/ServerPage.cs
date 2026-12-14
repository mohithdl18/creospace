using System.Net;

namespace CreoSpace.Api.Endpoints;

/// <summary>
/// Shell for the few pages the server renders itself (joining from an invite, resetting a password, confirming an email),
/// so links in emails and messages work on any device, with or without the app. Plain HTML and CSS, no script.
/// </summary>
public static class ServerPage
{
    /// <summary>Content-Security-Policy for these pages: inline styles only, forms post back to this server.</summary>
    public const string Csp = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";

    public static IResult Render(string title, string body, int status = 200)
    {
        var html = $$"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta name="robots" content="noindex"><meta name="referrer" content="no-referrer">
            <title>{{E(title)}} · CREO SPACE</title>
            <style>
              *{box-sizing:border-box} body{margin:0;min-height:100vh;display:grid;place-items:center;background:#F2F3F5;font:15px/1.5 system-ui,-apple-system,'Segoe UI',Roboto,sans-serif;color:#171717;padding:20px}
              .card{width:100%;max-width:420px;background:#fff;border-radius:24px;padding:32px;box-shadow:0 8px 24px -12px rgba(17,17,17,.12)}
              .logo{display:flex;align-items:center;gap:10px;font-weight:600;letter-spacing:.04em;margin-bottom:28px}
              .mark{width:28px;height:28px;border-radius:50%;background:#111;display:grid;place-items:center}.mark i{width:10px;height:10px;border-radius:50%;background:#D4FF00}
              h1{font-size:22px;font-weight:600;margin:8px 0}.muted,.hint{color:#737373}.hint{font-size:12px;margin:-4px 0 0}
              .badge{display:inline-block;background:#D4FF00;border-radius:999px;padding:2px 10px;font-size:12px;font-weight:600}
              .email{font-weight:600;font-size:17px;margin:4px 0}
              .error{background:#FEF2F2;color:#B91C1C;border-radius:12px;padding:10px 12px}
              form{display:flex;flex-direction:column;gap:14px;margin-top:18px} label{display:flex;flex-direction:column;gap:6px;font-size:13px;color:#525252}
              input{height:46px;border:1px solid #E7E7E7;border-radius:14px;padding:0 14px;font:inherit;color:#171717;background:#FAFAFA}
              input:focus{outline:2px solid #111;background:#fff}
              button{height:48px;border:0;border-radius:999px;background:#111;color:#fff;font:inherit;font-weight:600;cursor:pointer}
            </style></head>
            <body><main class="card"><div class="logo"><span class="mark"><i></i></span>CREO SPACE</div>{{body}}</main></body></html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }

    public static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
}
