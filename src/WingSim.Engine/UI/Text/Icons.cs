namespace WingSim.Engine.UI.Text;

/// <summary>
/// Material Icons code points used by the UI (Google, Apache-2.0; see Content/Fonts/MaterialIcons). Only these
/// are rasterised into the atlas, so an icon must be listed in <see cref="All"/> to be drawable.
/// </summary>
public static class Icons
{
    public const char Flight = '';
    public const char FlightTakeoff = '';
    public const char FlightLand = '';
    public const char Place = '';
    public const char Schedule = '';
    public const char Cloud = '';
    public const char CloudQueue = '';
    public const char PartlyCloudy = '';
    public const char FilterDrama = '';
    public const char Settings = '';
    public const char Search = '';
    public const char Play = '';
    public const char Close = '';
    public const char Check = '';
    public const char CheckCircle = '';
    public const char ArrowBack = '';
    public const char ChevronLeft = '';
    public const char ChevronRight = '';
    public const char ExpandMore = '';
    public const char Fuel = '';
    public const char Scale = '';
    public const char Luggage = '';
    public const char Person = '';
    public const char Event = '';
    public const char Today = '';
    public const char Public = '';
    public const char Keyboard = '';
    public const char Gamepad = '';
    public const char Monitor = '';
    public const char Straighten = '';
    public const char Speed = '';
    public const char Visibility = '';
    public const char WaterDrop = '';
    public const char Logout = '';
    public const char Restart = '';
    public const char Home = '';
    public const char Info = '';
    public const char Warning = '';
    public const char Add = '';
    public const char Remove = '';
    public const char Delete = '';
    public const char Edit = '';
    public const char NightsStay = '';
    public const char Sunny = '';
    public const char Twilight = '';
    public const char Brightness = '';
    public const char Layers = '';
    public const char MyLocation = '';
    public const char Navigation = '';
    public const char Explore = '';
    public const char Map = '';
    public const char Landscape = '';
    public const char Tune = '';
    public const char Refresh = '';
    public const char Pause = '';
    public const char Bolt = '';
    public const char Thunderstorm = '';
    public const char Foggy = '';
    public const char Snowflake = '';
    public const char Snowing = '';
    public const char Thermostat = '';
    public const char Air = '';
    public const char Umbrella = '';
    public const char Grain = '';
    public const char Storm = '';
    public const char Radar = '';
    public const char SatelliteAlt = '';
    public const char LocalAirport = '';
    public const char ConnectingAirports = '';
    public const char DepartureBoard = '';
    public const char CalendarMonth = '';
    public const char AccessTime = '';
    public const char Height = '';
    public const char Terrain = '';
    public const char Mouse = '';
    public const char Fullscreen = '';
    public const char DisplaySettings = '';
    public const char Power = '';
    public const char Undo = '';
    public const char Circle = '';
    public const char RadioUnchecked = '';
    public const char Error = '';
    public const char Route = '';
    public const char Language = '';
    public const char TravelExplore = '';
    public const char Balance = '';
    public const char Inventory = '';
    public const char Timer = '';
    public const char Opacity = '';
    public const char Flare = '';
    public const char VolumeUp = '';
    public const char VerticalAlignTop = '';

    /// <summary>Every icon above (rasterised into the atlas).</summary>
    public static IReadOnlyCollection<int> All { get; } = typeof(Icons)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.FieldType == typeof(char))
        .Select(f => (int)(char)f.GetRawConstantValue()!)
        .ToArray();

    /// <summary>Glyph for a weather preset's symbolic icon name (data/weather/*.json "icon").</summary>
    public static char ForWeather(string name) => name switch
    {
        "clear" => Sunny,
        "few" => PartlyCloudy,
        "scattered" => FilterDrama,
        "broken" => CloudQueue,
        "overcast" => Cloud,
        "rain" => Umbrella,
        "thunderstorm" => Thunderstorm,
        "fog" => Foggy,
        "hot" => Thermostat,
        "cold" => Snowflake,
        "wind" => Air,
        "snow" => Snowing,
        _ => Cloud,
    };
}
