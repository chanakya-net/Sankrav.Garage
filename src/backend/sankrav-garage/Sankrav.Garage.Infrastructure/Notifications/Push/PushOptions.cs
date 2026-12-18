using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Sankrav.Garage.Infrastructure.Notifications.Push;

/// <summary>
/// Push notifications (FCM HTTP v1). Off unless both a Firebase project ID and service-account credentials are
/// set: then nothing is sent and the dispatcher does not run, but phones can still register.
/// </summary>
public sealed class PushOptions
{
    public const string SectionName = "Push";

    public FirebasePushOptions Firebase { get; init; } = new();

    /// <summary>How often the dispatcher looks for new alerts and due retries.</summary>
    public int PollIntervalSeconds { get; init; } = 5;

    public bool IsFirebaseConfigured => Firebase.IsComplete;

    /// <summary>Read straight from configuration so the services can be chosen before the container is built.</summary>
    public static bool IsFirebaseConfiguredIn(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new PushOptions();
        configuration.GetSection(SectionName).Bind(options);
        return options.IsFirebaseConfigured;
    }
}

public sealed class FirebasePushOptions
{
    public string? ProjectId { get; init; }

    /// <summary>The service-account key JSON itself (from a secret store). Never logged.</summary>
    public string? ServiceAccountJson { get; init; }

    /// <summary>Or a path to the service-account key file.</summary>
    public string? ServiceAccountFile { get; init; }

    public bool HasProject => !string.IsNullOrWhiteSpace(ProjectId);

    public bool HasCredentials => !string.IsNullOrWhiteSpace(ServiceAccountJson) || !string.IsNullOrWhiteSpace(ServiceAccountFile);

    public bool IsComplete => HasProject && HasCredentials;

    public override string ToString() => nameof(FirebasePushOptions);
}

/// <summary>Refuses half a configuration at startup rather than silently not sending.</summary>
public sealed class PushOptionsValidator : IValidateOptions<PushOptions>
{
    public ValidateOptionsResult Validate(string? name, PushOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var firebase = options.Firebase;
        if (firebase.HasProject != firebase.HasCredentials)
        {
            return ValidateOptionsResult.Fail(
                "Push:Firebase needs both ProjectId and ServiceAccountJson (or ServiceAccountFile), or neither.");
        }

        if (!string.IsNullOrWhiteSpace(firebase.ServiceAccountJson) && !string.IsNullOrWhiteSpace(firebase.ServiceAccountFile))
        {
            return ValidateOptionsResult.Fail("Push:Firebase takes ServiceAccountJson or ServiceAccountFile, not both.");
        }

        return options.PollIntervalSeconds is < 1 or > 300
            ? ValidateOptionsResult.Fail("Push:PollIntervalSeconds must be between 1 and 300.")
            : ValidateOptionsResult.Success;
    }
}
