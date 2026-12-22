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
                TweakChangeScope.TryRecordKeyDeletion(keyPath);
            }
        }
        catch (Exception exception)
        {
            App.logger.Warn(exception, $"[TWEAKJOURNAL] Unable to capture registry key deletion: {keyPath}");
            TweakChangeScope.MarkUnjournaled($"key deletion: {keyPath}");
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
