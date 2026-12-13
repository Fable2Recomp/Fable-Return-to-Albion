namespace Refii.Titles.Fable2;

public interface IEngine_MorphMirrorPage
{
    int Count { get; }
    int Selected { get; }
    string Title(int row);
    string Display(int row);
    string Subtitle { get; }
    string Status { get; }
}
