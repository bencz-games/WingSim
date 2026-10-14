using WingSim.Game;

var options = CommandLineOptions.Parse(args);
if (options.ListAircraft)
{
    AircraftList.Print(Path.Combine(WingSim.Core.IO.DataPaths.Root, "aircraft"), Console.Out);
    return;
}
if (options.HiddenWindow)
    NativeEnvironment.Set("MG_HIDDEN_WINDOW", "1"); // read by the runtime when the window is shown
using var game = new WingSimGame(options);
game.Run();
