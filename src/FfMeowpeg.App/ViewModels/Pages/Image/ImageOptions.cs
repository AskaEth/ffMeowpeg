using FfMeowpeg.Core.Contracts;
using FfMeowpeg.Core.Image;

namespace FfMeowpeg.App.ViewModels.Pages.Image;

public enum ImagePageMode
{
    Still,
    Animated,
    FrameSequence,
    SequenceVideo,
    Rename
}

public sealed record ImageModeOption(ImagePageMode Value, string Label);

public sealed record ChromaOption(ImageChromaSubsampling Value, string Label);

public sealed record FitOption(ImageFitMode Value, string Label);

public sealed record RotationOption(int Value, string Label);

public sealed record OrientationOption(ImageExifOrientation Value, string Label);

public sealed record ConflictOption(OutputConflictPolicy Value, string Label);

public sealed record AnimatedFormatOption(ImageAnimatedFormat Value, string Label);

public sealed record PaletteOption(ImagePaletteMode Value, string Label);

public sealed record SequenceFormatOption(ImageSequenceVideoFormat Value, string Label);

public sealed record ImageStructureItem(string FileName, string RelativePath, string OutputPath);
