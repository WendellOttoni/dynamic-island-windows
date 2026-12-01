using System;
using Microsoft.Win32;

namespace DynamicIsland;

/// <summary>Inicialização automática com o Windows (chave Run do usuário atual, sem administrador).</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "DynamicIsland";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(RunValue) is not null;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Retorna false se o registro não pôde ser alterado.</summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
                key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
            else
                key.DeleteValue(RunValue, throwOnMissingValue: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
