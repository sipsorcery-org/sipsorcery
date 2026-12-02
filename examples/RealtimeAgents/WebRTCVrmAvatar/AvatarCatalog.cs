//-----------------------------------------------------------------------------
// Filename: AvatarCatalog.cs
//
// Description: The avatar models the example can show: every VRM, GLB and glTF
// file under a folder, each loaded the first time it's wanted and then shared by
// every call.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 01 Dec 2026  Aaron Clauson   Created, for the move off Godot.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents.Avatars;

namespace WebRTCVrmAvatar;

/// <summary>
/// The avatar models under a folder, found anywhere beneath it. A <c>female</c> or
/// <c>male</c> folder on a model's path sets its voice gender, so
/// <c>Models/female/Alice.vrm</c> speaks with a female voice.
/// </summary>
public sealed class AvatarCatalog
{
    private static readonly string[] Extensions = [".vrm", ".glb", ".gltf"];

    private readonly ILoggerFactory _loggerFactory;
    private readonly ConcurrentDictionary<string, Lazy<GlbAvatarModel>> _models = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A model file: its name (the file name, without the extension), path and voice gender.</summary>
    public sealed record Entry(string Name, string Path, string? Gender);

    private AvatarCatalog(string folder, string? actionsFolder, IReadOnlyList<Entry> entries, ILoggerFactory loggerFactory)
    {
        Folder = folder;
        ActionsFolder = actionsFolder;
        Entries = entries;
        _loggerFactory = loggerFactory;
    }

    /// <summary>The folder the models were found in.</summary>
    public string Folder { get; }

    /// <summary>The VRM Animation (.vrma) clips every VRM model can act out, or null for none.</summary>
    public string? ActionsFolder { get; }

    /// <summary>The models, by name.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>Finds the models under <paramref name="folder"/>.</summary>
    /// <param name="folder">Where the models are; it needn't exist.</param>
    /// <param name="actionsFolder">A folder of .vrma clips, or null for none.</param>
    /// <param name="loggerFactory">Logging.</param>
    public static AvatarCatalog Scan(string folder, string? actionsFolder, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger<AvatarCatalog>();
        var entries = new List<Entry>();

        if (Directory.Exists(folder))
        {
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (entries.Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    logger.LogWarning("Skipping the avatar model {File}: another model is already called {Name}.", file, name);
                    continue;
                }
                entries.Add(new Entry(name, file, GenderFromPath(folder, file)));
            }
        }

        entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

        if (entries.Count == 0)
        {
            logger.LogWarning("No avatar models (.vrm, .glb, .gltf) in {Folder}; set AVATAR_MODELS_DIR or --models to where yours are.", folder);
        }
        else
        {
            logger.LogInformation("Avatar models in {Folder}: {Models}. Actions from {Actions}.", folder,
                string.Join(", ", entries.Select(e => e.Gender == null ? e.Name : $"{e.Name} ({e.Gender})")),
                actionsFolder ?? "nowhere");
        }

        return new AvatarCatalog(folder, actionsFolder, entries, loggerFactory);
    }

    /// <summary>The model with this name, ignoring case; null if there's none.</summary>
    public Entry? Find(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : Entries.FirstOrDefault(e => e.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The model, loaded on first use and kept. A full VRM takes up to a second or so, so
    /// call this off the request path where it matters.
    /// </summary>
    /// <exception cref="Exception">The model couldn't be loaded; asking again fails the same way.</exception>
    public GlbAvatarModel Load(Entry entry) =>
        _models.GetOrAdd(entry.Path, path => new Lazy<GlbAvatarModel>(
            () => GlbAvatarModel.Load(path, ActionsFolder, loggerFactory: _loggerFactory))).Value;

    /// <summary>The model if it's already loaded, without loading it; null if it isn't (or couldn't be).</summary>
    public GlbAvatarModel? Loaded(Entry entry) =>
        _models.TryGetValue(entry.Path, out var model) && model.IsValueCreated ? model.Value : null;

    // The nearest female or male folder between the catalog's folder and the file.
    private static string? GenderFromPath(string folder, string file)
    {
        var relative = Path.GetRelativePath(folder, Path.GetDirectoryName(file)!);
        var folders = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return folders.Reverse().FirstOrDefault(f =>
            f.Equals("female", StringComparison.OrdinalIgnoreCase) || f.Equals("male", StringComparison.OrdinalIgnoreCase))
            ?.ToLowerInvariant();
    }
}
