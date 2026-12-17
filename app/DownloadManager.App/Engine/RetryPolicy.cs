using System.Net.Sockets;

namespace DownloadManager.App.Engine;

/// <summary>Only the scheduler spends retry attempts, once per failed run across all workers.</summary>
internal static class RetryPolicy
{
    internal static TimeSpan? Delay(int attempt) => attempt switch
    {
        1 => TimeSpan.FromSeconds(5),
        2 => TimeSpan.FromSeconds(15),
        3 => TimeSpan.FromSeconds(60),
        _ => null,
    };

    // Caller handles user cancellation and site holds first. Never infer a network failure from
    // an arbitrary IOException (it could be a local disk) or an opaque tool error.
    internal static bool IsTransient(Exception error) => error switch
    {
        EngineException { StatusCode: int status } => Temporary(status),
        EngineException { Transient: true } => true,
        EngineException { InnerException: HttpRequestException or TimeoutException } e => IsTransient(e.InnerException!),
        HttpRequestException { StatusCode: { } code } => Temporary((int)code),
        HttpRequestException e => e.HttpRequestError is HttpRequestError.ConnectionError
            or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded
            || e.InnerException is SocketException or TimeoutException,
        TimeoutException or OperationCanceledException => true,
        _ => false,
    };

    static bool Temporary(int code) => code is 408 or 500 or 502 or 503 or 504;

    // Never retry an item refused by a server just because another worker lost its connection.
    internal static Exception? Prefer(Exception? left, Exception? right)
    {
        static int Priority(Exception? e) => e switch
        {
            null => 0,
            OperationCanceledException => 1,
            SiteHeldException => 2,
            EngineException { StatusCode: 429 } => 3,
            _ when IsTransient(e) => 4,
            _ => 5,
        };
        return Priority(right) > Priority(left) ? right : left;
    }
}
