using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Game.Rendering;

/// <summary>
/// Manages the active visual theme and notifies subscribers on live theme switches.
/// </summary>
public sealed class ThemeManager
{
    private readonly UiTheme[] _themes;

    public ThemeManager(VisualThemeId initialTheme = VisualThemeId.NeonGlass)
    {
        IReadOnlyList<ThemeDefinition> defs = ThemeCatalog.All;
        _themes = new UiTheme[defs.Count];
        for (int i = 0; i < defs.Count; i++)
            _themes[i] = new UiTheme(defs[i]);

        Current = ResolveTheme(initialTheme);
    }

    public UiTheme Current { get; private set; }
    public IReadOnlyList<UiTheme> AllThemes => _themes;
    public event Action<UiTheme>? OnThemeChanged;

    public void SetTheme(VisualThemeId id)
    {
        UiTheme next = ResolveTheme(id);
        if (ReferenceEquals(next, Current) || next.Id == Current.Id)
            return;

        Current = next;
        OnThemeChanged?.Invoke(next);
    }

    private UiTheme ResolveTheme(VisualThemeId id)
    {
        for (int i = 0; i < _themes.Length; i++)
        {
            if (_themes[i].Id == id)
                return _themes[i];
        }

        return _themes[0];
    }
}
