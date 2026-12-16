namespace EveOPreview.Configuration.Implementation;

/// <summary>Source client pixels shown by a cropped preview, plus the client size used to capture it.</summary>
public sealed record ThumbnailCropRegion
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 256;
    public int Height { get; set; } = 256;
    public int ReferenceWidth { get; set; }
    public int ReferenceHeight { get; set; }
}
