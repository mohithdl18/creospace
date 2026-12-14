namespace CreoSpace.App;

public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new MainPage())
        {
            Title = "CREO SPACE",
            MinimumWidth = 360,
            MinimumHeight = 600,
        };
}
