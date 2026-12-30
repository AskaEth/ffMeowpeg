namespace FfMeowpeg.Core.Video;

/// <summary>
/// Raised when the requested video settings cannot be expressed as a valid ffmpeg command line, for
/// example a 10-bit H.264 request or an encoder the chosen container cannot carry.
/// </summary>
public sealed class VideoConfigurationException : Exception
{
    public VideoConfigurationException(string message)
        : base(message)
    {
    }

    public VideoConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
