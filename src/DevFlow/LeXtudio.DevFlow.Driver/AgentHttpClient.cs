namespace LeXtudio.DevFlow.Driver;

/// <summary>Creates the HTTP clients that talk to a DevFlow agent.</summary>
public static class AgentHttpClient
{
    /// <summary>
    /// Creates a client that does not follow redirects. The agent API never redirects, and an agent on a phone is
    /// reached through a bridge: a redirect from there must not send this computer's requests elsewhere.
    /// </summary>
    public static HttpClient Create(TimeSpan timeout)
        => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = timeout };
}
