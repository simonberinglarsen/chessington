using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chessington.Client;

/// <summary>
/// User settings persisted to settings.json next to the client executable.
/// </summary>
internal sealed class GameSettings
{
    public static readonly (int W, int H)[] WindowSizes =
    {
        (1280, 800), (1600, 900), (1920, 1080), (2560, 1440),
    };

    public static readonly double[] SensitivitySteps =
    {
        0.50, 0.75, 1.00, 1.25, 1.50, 1.75, 2.00,
    };

    public static readonly double[] FovSteps =
    {
        60, 65, 70, 75, 80, 85, 90, 95, 100,
    };

    public static readonly double[] VolumeSteps =
    {
        0.0, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0,
    };

    public bool Fullscreen { get; set; }
    public bool VSync { get; set; } = true;
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 800;
    public double MouseSensitivity { get; set; } = 1.00;
    public double FovDegrees { get; set; } = 70;
    public bool MusicEnabled { get; set; } = true;
    public double MasterVolume { get; set; } = 1.00;
    public double SfxVolume { get; set; } = 1.00;
    public string CpuLevel { get; set; } = "Grandmaster";

    [JsonIgnore]
    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static GameSettings Load()
    {
        bool exists = false;
        try
        {
            exists = File.Exists(FilePath);
            if (exists)
            {
                GameSettings? loaded = JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(FilePath));
                if (loaded is not null)
                {
                    loaded.Normalize();
                    ClientLog.Write($"[settings] Load existing {FilePath}: fullscreen={loaded.Fullscreen} vsync={loaded.VSync} size={loaded.WindowWidth}x{loaded.WindowHeight} sens={loaded.MouseSensitivity} fov={loaded.FovDegrees} music={loaded.MusicEnabled} master={loaded.MasterVolume} sfx={loaded.SfxVolume} cpu={loaded.CpuLevel}");
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            // Corrupt or unreadable settings: fall back to defaults.
            ClientLog.Write($"[settings] Load failed ({ex.GetType().Name}: {ex.Message}) from {FilePath}; using defaults");
        }

        var defaults = new GameSettings();
        ClientLog.Write($"[settings] Load: exists={exists} path={FilePath} -> using defaults fullscreen={defaults.Fullscreen} vsync={defaults.VSync} size={defaults.WindowWidth}x{defaults.WindowHeight} sens={defaults.MouseSensitivity} fov={defaults.FovDegrees} music={defaults.MusicEnabled} master={defaults.MasterVolume} sfx={defaults.SfxVolume} cpu={defaults.CpuLevel}");
        return defaults;
    }

    public void Save()
    {
        try
        {
            Normalize();
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            ClientLog.Write($"[settings] Save ok {FilePath}: fullscreen={Fullscreen} vsync={VSync} size={WindowWidth}x{WindowHeight} sens={MouseSensitivity} fov={FovDegrees} music={MusicEnabled} master={MasterVolume} sfx={SfxVolume} cpu={CpuLevel}");
        }
        catch (Exception ex)
        {
            // Never let a settings write failure break the game.
            ClientLog.Write($"[settings] Save FAILED {FilePath}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Normalize()
    {
        if (Array.FindIndex(WindowSizes, z => z.W == WindowWidth && z.H == WindowHeight) < 0)
        {
            WindowWidth = 1280;
            WindowHeight = 800;
        }

        MouseSensitivity = SensitivitySteps[NearestIndex(SensitivitySteps, MouseSensitivity)];
        FovDegrees = FovSteps[NearestIndex(FovSteps, FovDegrees)];
        MasterVolume = VolumeSteps[NearestIndex(VolumeSteps, MasterVolume)];
        SfxVolume = VolumeSteps[NearestIndex(VolumeSteps, SfxVolume)];
        // Accept current level names, abbreviations and the legacy Easy/Normal/Hard strings.
        CpuLevel = CpuLevel.Trim().ToLowerInvariant() switch
        {
            "clubplayer" or "club" => "ClubPlayer",
            "tournamentplayer" or "tournament" => "TournamentPlayer",
            "nationalmaster" or "national" or "nm" => "NationalMaster",
            "fidemaster" or "fide" or "fm" => "FideMaster",
            "internationalmaster" or "international" or "im" or "easy" or "e" => "InternationalMaster",
            "grandmaster" or "gm" or "normal" or "n" or "medium" => "Grandmaster",
            "supergrandmaster" or "sgm" or "hard" or "h" => "SuperGrandmaster",
            _ => "Grandmaster",
        };
    }

    public static int NearestIndex(double[] steps, double value)
    {
        int best = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < steps.Length; i++)
        {
            double d = Math.Abs(steps[i] - value);
            if (d < bestDist)
            {
                bestDist = d;
                best = i;
            }
        }

        return best;
    }
}
