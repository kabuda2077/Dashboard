namespace Dashboard;

internal sealed record RoutingProbeTarget(string Id, string Host, string Path, int Port = 443);

internal static class DiagnosticTargets
{
    internal static readonly HashSet<string> LatencyIds =
        ["bilibili", "tencent", "taobao", "github", "cloudflare", "google", "telegram", "youtube"];

    internal static readonly RoutingProbeTarget[] RoutingTargets =
    [
        new("alibaba", "www.aliyun.com", "/robots.txt"),
        new("youtube", "www.youtube.com", "/robots.txt"),
        new("google", "www.google.com", "/robots.txt"),
        new("telegram", "telegram.org", "/robots.txt"),
        new("cloudflare", "www.cloudflare.com", "/cdn-cgi/trace"),
        new("chatgpt", "chatgpt.com", "/robots.txt"),
        new("bilibili", "www.bilibili.com", "/robots.txt"),
        new("github", "github.com", "/robots.txt")
    ];
}
