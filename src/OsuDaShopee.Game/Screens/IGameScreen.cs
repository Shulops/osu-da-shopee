namespace OsuDaShopee.Game.Screens;

/// <summary>
/// Contract for top-level screens and overlays managed by <see cref="ScreenManager"/>.
/// </summary>
public interface IGameScreen
{
    void OnEnter();
    void OnExit();
    void Update(double dtSec);
    void Render();
}
