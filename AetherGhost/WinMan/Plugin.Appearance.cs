using LocalToolkit.Styling;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private UiColorEditor? colorEditor;
    private UiPaint.Scope BeginUiAppearance() => new(preferences?.Current.UiColors, 0, colorEditor);

    private void DrawColorEditor()
    {
        if (preferences == null) return;
        (colorEditor ??= new()).Draw(preferences.Current.UiColors, 0, colors =>
            StoreAppearance(config => config.UiColors = colors));
    }
}
