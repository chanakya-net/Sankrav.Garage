namespace Sankrav.Garage.Domain.Enums;

public enum PhotoKind
{
    FuelGauge = 1,
    Outside = 2,
    Damage = 3,
    Other = 4,
    Inside = 5,
}

/// <summary>Where the time a photo was taken came from.</summary>
public enum PhotoTimeSource
{
    /// <summary>The camera's own DateTimeOriginal in the photo file.</summary>
    File = 1,

    /// <summary>The phone clock when the photo arrived in the app.</summary>
    Device = 2,
}

/// <summary>Where the location a photo was taken came from.</summary>
public enum PhotoLocationSource
{
    /// <summary>Location was refused or unavailable. The photo is still saved.</summary>
    None = 0,

    /// <summary>The GPS fields in the photo file.</summary>
    File = 1,

    /// <summary>The phone's location service when the photo was taken.</summary>
    Device = 2,
}
