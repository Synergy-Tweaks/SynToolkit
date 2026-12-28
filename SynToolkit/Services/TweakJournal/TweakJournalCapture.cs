#nullable enable

using Microsoft.Win32;
using SynToolkit.Utils;
using System;

namespace SynToolkit.Services.TweakJournal;

/// <summary>
/// Called by RegistryHelper right before it writes. Never throws, so journaling cannot block a tweak.
/// </summary>
internal static class TweakJournalCapture
{
    /// <summary>Captures the value and any key that the write is about to create.</summary>
    public static void CaptureSetValue(string keyPath, string? valueName)
    {
        CaptureKeyCreation(keyPath);
        CaptureValueBeforeWrite(keyPath, valueName);
    }

    public static void CaptureKeyCreation(string keyPath)
    {
        if (!TweakChangeScope.IsActive)
        {
            return;
        }

        try
        {
            if (!RegistryHelper.TryKeyExists(keyPath, out bool keyExists))
            {
                TweakChangeScope.MarkUnjournaled($"key creation: {keyPath}");
                return;
            }

            if (keyExists)
            {
                return;
            }

            // Parents first, so undo removes the deepest key first.
            string[] parts = keyPath.Split('\\');
            for (int length = 2; length <= parts.Length; length++)
            {
                string path = string.Join('\\', parts[..length]);
                if (!RegistryHelper.TryKeyExists(path, out bool pathExists))
                {
                    TweakChangeScope.MarkUnjournaled($"key creation: {path}");
                    return;
                }

                if (!pathExists)
                {
                    TweakChangeScope.TryRecordKeyCreation(path);
                }
            }
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, $"[TWEAKJOURNAL] Unable to capture registry key creation: {keyPath}");
            TweakChangeScope.MarkUnjournaled($"key creation: {keyPath}");
        }
    }

    public static void CaptureValueBeforeWrite(string keyPath, string? valueName)
    {
        if (!TweakChangeScope.IsActive)
        {
            return;
        }

        try
        {
            // An unreadable value must not be journaled as absent: undo would then delete real data.
            if (!RegistryHelper.TryReadValueWithKind(keyPath, valueName, out object? value, out RegistryValueKind? kind)
                || (value is null && kind is not null)
                || (value is not null && !IsSupported(kind)))
            {
                TweakChangeScope.MarkUnjournaled($"unreadable: {keyPath}\\{valueName}");
                return;
            }

            TweakChangeScope.TryRecord(keyPath, valueName, RegistryValueSnapshot.FromRaw(value is not null, kind, value));
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, $"[TWEAKJOURNAL] Unable to capture registry value: {keyPath}\\{valueName}");
            TweakChangeScope.MarkUnjournaled($"unreadable: {keyPath}\\{valueName}");
        }
    }

    public static void CaptureKeyDeletion(string keyPath)
    {
        if (!TweakChangeScope.IsActive)
        {
            return;
        }

        try
        {
            if (RegistryHelper.KeyExists(keyPath))
            {
                CaptureTree(keyPath);
            }
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, $"[TWEAKJOURNAL] Unable to capture registry key deletion: {keyPath}");
            TweakChangeScope.MarkUnjournaled($"key deletion: {keyPath}");
        }
    }

    private static void CaptureTree(string keyPath)
    {
        TweakChangeScope.TryRecordKeyDeletion(keyPath);
        RegistryHelper.GetNames(keyPath, out string[] valueNames, out string[] subKeyNames);

        foreach (string valueName in valueNames)
        {
            CaptureValueBeforeWrite(keyPath, valueName);
        }

        foreach (string subKeyName in subKeyNames)
        {
            CaptureTree(keyPath + "\\" + subKeyName);
        }
    }

    // RegistryValueSnapshot cannot round-trip REG_NONE or driver-specific kinds.
    private static bool IsSupported(RegistryValueKind? kind)
    {
        return kind is RegistryValueKind.DWord
            or RegistryValueKind.QWord
            or RegistryValueKind.String
            or RegistryValueKind.ExpandString
            or RegistryValueKind.MultiString
            or RegistryValueKind.Binary;
    }
}
