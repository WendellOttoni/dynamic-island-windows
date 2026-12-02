using System;
using System.IO;
using System.Text.Json;

namespace DynamicIsland;

public enum DockSide { Left, Top, Right, Bottom }

/// <summary>Posição ao longo da borda: início (cima/esquerda), centro ou fim (baixo/direita).</summary>
public enum EdgeAlign { Start, Center, End }

/// <summary>
/// Sólido: sem desfoque. Vidro: desfoque leve do que está atrás. Fosco: desfoque forte (acrílico).
/// O quanto se vê através do fundo é controlado à parte, por <see cref="AppSettings.Transparency"/>.
/// </summary>
public enum IslandEffect { Solid, Glass, Frosted }

public sealed class AppSettings
{
    public DockSide Dock { get; set; } = DockSide.Right;
    public EdgeAlign Align { get; set; } = EdgeAlign.Center;
    public IslandEffect Effect { get; set; } = IslandEffect.Solid;
    public string Color { get; set; } = "#121212";

    /// <summary>0 = fundo opaco … 0,85 = quase invisível.</summary>
    public double Transparency { get; set; } = 0.06;

    /// <summary>Quanto tempo o mouse precisa ficar na borda antes de o cartão abrir (evita aberturas acidentais).</summary>
    public int OpenDelayMs { get; set; } = 150;

    /// <summary>A pílula faz uma animação curta quando a música muda (o cartão não abre).</summary>
    public bool NudgeOnTrackChange { get; set; } = true;

    /// <summary>O picture-in-picture do navegador aparece dentro do cartão em vez de numa janela solta.</summary>
    public bool VideoInIsland { get; set; } = true;

    /// <summary>Com vídeo na ilha, o cartão fica aberto mesmo com o mouse longe.</summary>
    public bool PinVideo { get; set; }

    /// <summary>Índice do monitor (0 = principal).</summary>
    public int Monitor { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DynamicIsland", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // Arquivo corrompido: volta ao padrão.
        }
        return new AppSettings();
    }

    /// <summary>Preferências só em memória (modo de geração de imagens): nunca toca no arquivo do usuário.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Transient { get; set; }

    public void Save()
    {
        if (Transient) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch
        {
            // Sem permissão de escrita: a escolha vale só para esta sessão.
        }
    }
}
