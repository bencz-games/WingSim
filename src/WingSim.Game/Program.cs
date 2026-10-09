using WingSim.Game;

var options = CommandLineOptions.Parse(args);
using var game = new WingSimGame(options);
game.Run();
