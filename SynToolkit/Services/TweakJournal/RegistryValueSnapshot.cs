#nullable enable

using Microsoft.Win32;
using System;

namespace SynToolkit.Services.TweakJournal;

/// <summary>
/// Serializable copy of one registry value, kept for later undo.
/// </summary>
public sealed class RegistryValueSnapshot
{
    public bool Existed { get; set; }

    public RegistryValueKind? Kind { get; set; }

    public uint? Dword { get; set; }

    public long? Qword { get; set; }

    public string? String { get; set; }

    public string[]? MultiString { get; set; }

    public string? BinaryBase64 { get; set; }

    public static RegistryValueSnapshot FromRaw(bool existed, RegistryValueKind? kind, object? value)
    {
        RegistryValueSnapshot snapshot = new()
        {
            Existed = existed
        };

        if (!existed || kind is null)
        {
            return snapshot;
        }

        snapshot.Kind = kind.Value;
        switch (kind.Value)
        {
            case RegistryValueKind.DWord:
                snapshot.Dword = value switch
                {
                    int signed => unchecked((uint)signed),
                    uint unsigned => unsigned,
                    long longValue => unchecked((uint)longValue),
                    _ => Convert.ToUInt32(value)
                };
                break;
            case RegistryValueKind.QWord:
                snapshot.Qword = value switch
                {
                    long signed => signed,
                    ulong unsigned => unchecked((long)unsigned),
                    _ => Convert.ToInt64(value)
                };
                break;
            case RegistryValueKind.String:
            case RegistryValueKind.ExpandString:
                snapshot.String = value?.ToString() ?? string.Empty;
                break;
            case RegistryValueKind.MultiString:
                snapshot.MultiString = value as string[] ?? Array.Empty<string>();
                break;
            case RegistryValueKind.Binary:
                snapshot.BinaryBase64 = value is byte[] bytes ? Convert.ToBase64String(bytes) : string.Empty;
                break;
            default:
                snapshot.String = value?.ToString() ?? string.Empty;
                break;
        }

        return snapshot;
    }

    /// <summary>
    /// Returns the raw value to hand back to RegistryHelper.SetValue, or null when the value did not exist.
    /// </summary>
    public object? ToRawValue()
    {
        if (!Existed || Kind is null)
        {
            return null;
        }

        return Kind.Value switch
        {
            RegistryValueKind.DWord => unchecked((int)(Dword ?? 0)),
            RegistryValueKind.QWord => Qword ?? 0L,
            RegistryValueKind.String => String ?? string.Empty,
            RegistryValueKind.ExpandString => String ?? string.Empty,
            RegistryValueKind.MultiString => MultiString ?? Array.Empty<string>(),
            RegistryValueKind.Binary => string.IsNullOrEmpty(BinaryBase64)
                ? Array.Empty<byte>()
                : Convert.FromBase64String(BinaryBase64),
            _ => String ?? string.Empty
        };
    }
}
