using WingSim.Game;

var options = CommandLineOptions.Parse(args);
if (options.ListAircraft)
{
    AircraftList.Print(Path.Combine(AppContext.BaseDirectory, "data", "aircraft"), Console.Out);
    return;
}
using var game = new WingSimGame(options);
game.Run();
