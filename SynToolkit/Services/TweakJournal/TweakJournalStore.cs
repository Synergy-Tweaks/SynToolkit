#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SynToolkit.Services.TweakJournal;

/// <summary>
/// Persists the tweak journal as JSON. Every mutation rewrites the file atomically.
/// </summary>
public sealed class TweakJournalStore
{
    public const int DefaultMaxEntries = 500;

    // NUL never appears in a registry value name, so it cannot collide with a real (Default) sibling.
    private const string DefaultValueMarker = "\0default";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly string _journalPath;
    private readonly int _maxEntries;
    private readonly JournalDocument _document;

    public TweakJournalStore()
        : this(DefaultJournalPath(), DefaultMaxEntries)
    {
    }

    public TweakJournalStore(string journalPath, int maxEntries = DefaultMaxEntries)
    {
        if (string.IsNullOrWhiteSpace(journalPath))
        {
            throw new ArgumentException("Journal path is required.", nameof(journalPath));
        }

        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "At least one entry must be kept.");
        }

        _journalPath = journalPath;
        _maxEntries = maxEntries;
        _document = LoadDocument();
    }

    public static string DefaultJournalPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SynToolkit",
            "tweak-journal.json");
    }

    public void Append(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_sync)
        {
            List<JournalEntry> trimmed = new();
            List<string> addedOriginalValues = new();
            List<string> addedOriginalServices = new();
            _document.Entries.Add(entry);

            foreach (RegistryChange change in entry.Changes)
            {
                if (change.ServiceName is not null && change.ServiceBefore is not null)
                {
                    if (_document.OriginalServices.TryAdd(change.ServiceName, change.ServiceBefore))
                    {
                        addedOriginalServices.Add(change.ServiceName);
                    }
                    continue;
                }

                if (change.KeyDeleted || change.KeyCreated)
                {
                    continue;
                }

                string originalKey = BuildOriginalKey(change.KeyPath, change.ValueName);
                if (!_document.OriginalValues.ContainsKey(originalKey))
                {
                    _document.OriginalValues[originalKey] = change.Before;
                    addedOriginalValues.Add(originalKey);
                }
            }

            while (_document.Entries.Count > _maxEntries)
            {
                trimmed.Add(_document.Entries[0]);
                _document.Entries.RemoveAt(0);
            }

            try
            {
                SaveUnsafe();
            }
            catch
            {
                // Keep memory identical to disk so a failed save is not treated as captured by undo.
                _document.Entries.Remove(entry);
                for (int i = trimmed.Count - 1; i >= 0; i--)
                {
                    _document.Entries.Insert(0, trimmed[i]);
                }

                foreach (string originalKey in addedOriginalValues)
                {
                    _document.OriginalValues.Remove(originalKey);
                }

                foreach (string serviceName in addedOriginalServices)
                {
                    _document.OriginalServices.Remove(serviceName);
                }

                throw;
            }
        }
    }

    /// <summary>Returns entries newest first.</summary>
    public IReadOnlyList<JournalEntry> GetEntries()
    {
        lock (_sync)
        {
            List<JournalEntry> entries = new(_document.Entries);
            entries.Reverse();
            return entries;
        }
    }

    public bool TryGetOriginal(string keyPath, string? valueName, out RegistryValueSnapshot? snapshot)
    {
        lock (_sync)
        {
            return _document.OriginalValues.TryGetValue(BuildOriginalKey(keyPath, valueName), out snapshot);
        }
    }

    public bool TryGetOriginalService(string serviceName, out ServiceState? state)
    {
        lock (_sync)
        {
            return _document.OriginalServices.TryGetValue(serviceName, out state);
        }
    }

    public bool SetBaselineIfMissing(JournalBaseline baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);

        lock (_sync)
        {
            if (_document.Baseline is not null)
            {
                return false;
            }

            _document.Baseline = baseline;
            SaveUnsafe();
            return true;
        }
    }

    public bool TryGetBaseline(out JournalBaseline? baseline)
    {
        lock (_sync)
        {
            baseline = _document.Baseline;
            return baseline is not null;
        }
    }

    internal static string BuildOriginalKey(string keyPath, string? valueName)
    {
        // Windows treats a null and an empty name as the same (Default) value.
        return keyPath + "|" + (string.IsNullOrEmpty(valueName) ? DefaultValueMarker : valueName);
    }

    private JournalDocument LoadDocument()
    {
        if (!File.Exists(_journalPath))
        {
            return new JournalDocument();
        }

        string json = File.ReadAllText(_journalPath);
        JournalDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<JournalDocument>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            Quarantine(exception, "Journal file is not valid JSON.");
            return new JournalDocument();
        }

        if (document is null)
        {
            Quarantine(null, "Journal file is empty.");
            return new JournalDocument();
        }

        if (document.Version > JournalDocument.CurrentVersion)
        {
            Quarantine(null, $"Journal file has unsupported version {document.Version}.");
            return new JournalDocument();
        }

        document.Entries ??= new List<JournalEntry>();
        document.Entries.RemoveAll(entry => entry is null);
        foreach (JournalEntry entry in document.Entries)
        {
            entry.Changes ??= new List<RegistryChange>();
            entry.Changes.RemoveAll(change => change is null);
            entry.UnjournaledNotes ??= new List<string>();
        }

        document.OriginalValues = new Dictionary<string, RegistryValueSnapshot>(
            document.OriginalValues ?? new Dictionary<string, RegistryValueSnapshot>(),
            StringComparer.OrdinalIgnoreCase);
        document.OriginalServices = new Dictionary<string, ServiceState>(
            document.OriginalServices ?? new Dictionary<string, ServiceState>(),
            StringComparer.OrdinalIgnoreCase);
        return document;
    }

    private void Quarantine(Exception? exception, string reason)
    {
        string backupPath = _journalPath + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        string backupNote = backupPath;
        try
        {
            File.Copy(_journalPath, backupPath, overwrite: true);
        }
        catch (Exception copyException)
        {
            // A failed backup must not stop the journal from recovering from an unreadable file.
            backupNote = $"unavailable ({copyException.Message})";
        }

        string message = $"[TWEAKJOURNAL] {reason} Starting fresh. Backup: {backupNote}";
        if (exception is null)
        {
            App.logger.Warn(message);
        }
        else
        {
            App.logger.Warn(exception, message);
        }
    }

    private void SaveUnsafe()
    {
        string? directory = Path.GetDirectoryName(_journalPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temporaryPath = _journalPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_document, JsonOptions));
        File.Move(temporaryPath, _journalPath, overwrite: true);
    }
}
