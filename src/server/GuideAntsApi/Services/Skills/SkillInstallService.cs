using AntRunner.ToolCalling.AssistantDefinitions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Guides.Skills;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Skills;

public sealed class SkillInstallService(ApplicationDbContext context) : ISkillInstallService
{
    private const string SkillFolderKind = "Skill";

    private readonly ApplicationDbContext _context = context;

    public sealed class SkillConflictException(string skillName)
        : InvalidOperationException($"Skill '{skillName}' already exists on this assistant.")
    {
        public string SkillName { get; } = skillName;
    }

    public async Task<AssistantSkillDto> InstallAsync(
        Guid assistantId,
        SkillInstallRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.SkillName))
        {
            throw new ArgumentException("Catalog skill name is required.", nameof(request));
        }

        var assistant = await _context.Assistants
            .FirstOrDefaultAsync(a => a.Id == assistantId, cancellationToken)
            ?? throw new InvalidOperationException($"Assistant '{assistantId}' was not found.");

        var (skill, snapshot) = await ResolveSnapshotAsync(request.SkillName, request.Version, cancellationToken);
        var manifest = snapshot.Files.FirstOrDefault(f =>
            f.RelativePath.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Catalog skill '{skill.Name}' version {snapshot.Version} has no SKILL.md.");

        var existingRows = await LoadSkillFileRowsAsync(assistantId, skill.Name, cancellationToken);
        var existingMeta = await _context.AssistantSkillMetas
            .FirstOrDefaultAsync(m => m.AssistantId == assistantId && m.SkillName == skill.Name, cancellationToken);

        if (existingRows.Count > 0 && existingMeta?.SkillId is null && !request.Overwrite)
        {
            throw new SkillConflictException(skill.Name);
        }

        var nextDisplayOrder = existingMeta?.DisplayOrder
            ?? await NextDisplayOrderAsync(assistantId, cancellationToken);

        ReplaceFiles(snapshot, assistantId, skill.Name, existingRows);
        await _context.SaveChangesAsync(cancellationToken);
        await SyncPinAsync(assistantId, skill, snapshot, manifest, nextDisplayOrder, cancellationToken);

        return await BuildDtoAsync(assistantId, skill.Name, cancellationToken);
    }

    public async Task<AssistantSkillDto> UpdateFromCatalogAsync(
        Guid assistantId,
        string skillName,
        SkillUpdateFromStoreRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(skillName))
        {
            throw new ArgumentException("Skill name is required.", nameof(skillName));
        }

        var meta = await _context.AssistantSkillMetas
            .FirstOrDefaultAsync(m => m.AssistantId == assistantId && m.SkillName == skillName, cancellationToken)
            ?? throw new InvalidOperationException($"Skill '{skillName}' was not found on this assistant.");
        if (meta.SkillId is null)
        {
            throw new InvalidOperationException(
                $"'{skillName}' is not installed from the skill catalog, so there is nothing to update.");
        }

        var skill = await _context.Skills
            .FirstOrDefaultAsync(s => s.Id == meta.SkillId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"The catalog entry for '{skillName}' no longer exists.");

        var (resolved, snapshot) = await ResolveSnapshotAsync(skill.Name, request?.Version, cancellationToken);
        var manifest = snapshot.Files.FirstOrDefault(f =>
            f.RelativePath.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Catalog skill '{resolved.Name}' version {snapshot.Version} has no SKILL.md.");

        var existingRows = await LoadSkillFileRowsAsync(assistantId, skill.Name, cancellationToken);
        ReplaceFiles(snapshot, assistantId, skill.Name, existingRows);
        await _context.SaveChangesAsync(cancellationToken);
        await SyncPinAsync(assistantId, resolved, snapshot, manifest, meta.DisplayOrder, cancellationToken);

        return await BuildDtoAsync(assistantId, skill.Name, cancellationToken);
    }

    /// <summary>
    /// Raised when a catalog entry exists but has no published snapshot to apply. Push endpoints
    /// answer 400 for this; <see cref="SkillNotFoundException"/> answers 404.
    /// </summary>
    public sealed class SkillNoVersionsException(string skillName)
        : InvalidOperationException($"Skill '{skillName}' has no published versions.")
    {
        public string SkillName { get; } = skillName;
    }

    /// <summary>Raised when the named skill is not in the catalog at all.</summary>
    public sealed class SkillNotFoundException(string skillName)
        : InvalidOperationException($"Skill '{skillName}' is not in the catalog.")
    {
        public string SkillName { get; } = skillName;
    }

    public async Task<SkillPushToGuidesResultDto> PushToGuidesAsync(
        string skillName,
        Guid? teamId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(skillName))
        {
            throw new ArgumentException("Skill name is required.", nameof(skillName));
        }

        var (skill, snapshot) = await ResolveSnapshotAsync(skillName, null, cancellationToken);
        var manifest = snapshot.Files.FirstOrDefault(f =>
            f.RelativePath.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Catalog skill '{skill.Name}' version {snapshot.Version} has no SKILL.md.");

        // Team-scoped push (team surfaces): only guides owned by the team are
        // touched, and the without-skill count is the team's own.
        var holderQuery = _context.Assistants.Where(a =>
            a.Kind == AssistantKind.Guide
            && (teamId == null ? true : a.OwnerTeamId == teamId));
        var scopedHolderIds = await holderQuery.Select(a => a.Id).ToListAsync(cancellationToken);
        var scopedHolderSet = scopedHolderIds.ToHashSet();

        // Membership is by name, in any state: pinned install, forked copy (pin dropped) or a
        // plain same-name local copy. Guides that do not have the skill are not in this set and
        // nothing is installed into them.
        var holders = await _context.AssistantSkillMetas
            .Where(m => m.SkillName == skill.Name)
            .ToListAsync(cancellationToken);
        if (teamId != null)
        {
            holders = holders.Where(m => scopedHolderSet.Contains(m.AssistantId)).ToList();
        }

        var holderAssistantIds = holders.Select(m => m.AssistantId).Distinct().ToList();
        var namesById = await _context.Assistants
            .Where(a => holderAssistantIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.Name, cancellationToken);

        var guidesWithoutSkill = teamId == null
            ? await _context.Assistants
                .Where(a => a.Kind == AssistantKind.Guide && !holderAssistantIds.Contains(a.Id))
                .CountAsync(cancellationToken)
            : await _context.Assistants
                .Where(a => a.Kind == AssistantKind.Guide && a.OwnerTeamId == teamId
                            && !holderAssistantIds.Contains(a.Id))
                .CountAsync(cancellationToken);

        var updated = new List<SkillPushGuideResultDto>();
        foreach (var holder in holders.OrderBy(m =>
                     namesById.TryGetValue(m.AssistantId, out var n) ? n : string.Empty,
                     StringComparer.OrdinalIgnoreCase))
        {
            var guideName = namesById.TryGetValue(holder.AssistantId, out var name)
                ? name
                : holder.AssistantId.ToString();
            var fromVersion = holder.CatalogVersion;
            // Local edits, not version drift: a pinned install that still matches the snapshot it
            // is pinned to has no local work to lose, even when the push carries a newer version.
            var overwroteLocalEdits = HasLocalEdits(holder, skill);

            try
            {
                await ApplySnapshotToGuideAsync(
                    holder.AssistantId, skill, snapshot, manifest, holder.DisplayOrder, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One guide failing must not roll back the guides already updated.
                updated.Add(new SkillPushGuideResultDto(
                    holder.AssistantId, guideName, fromVersion, snapshot.Version,
                    overwroteLocalEdits, ex.Message));
                continue;
            }

            updated.Add(new SkillPushGuideResultDto(
                holder.AssistantId, guideName, fromVersion, snapshot.Version, overwroteLocalEdits));
        }

        return new SkillPushToGuidesResultDto(
            skill.Name, snapshot.Version, updated, guidesWithoutSkill);
    }

    /// <summary>True when this holder's copy is not a clean install of the snapshot it is pinned
    /// to: un-pinned (authored, imported, or forked by editing) or pinned to a snapshot whose
    /// SKILL.md bytes the local copy no longer matches.</summary>
    private static bool HasLocalEdits(AssistantSkillMeta holder, Skill skill)
    {
        if (holder.SkillId is null || holder.CatalogVersion is null)
        {
            return true;
        }

        var pinned = skill.Versions.FirstOrDefault(v => v.Version == holder.CatalogVersion);
        return pinned is null
            || !string.Equals(holder.ContentHash, pinned.ContentHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Replaces one guide's copy of the skill with the snapshot and re-pins it, in a
    /// single transaction so a partially written package never becomes visible to the runtime.</summary>
    private async Task ApplySnapshotToGuideAsync(
        Guid assistantId,
        Skill skill,
        SkillVersion snapshot,
        SkillFile manifest,
        int displayOrder,
        CancellationToken cancellationToken)
    {
        // One transaction per guide on a relational provider so a partially written package never
        // becomes visible to the runtime; the in-memory provider used by tests supports none.
        var useTransaction = _context.Database.IsRelational();
        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = useTransaction
                ? await _context.Database.BeginTransactionAsync(cancellationToken)
                : null;

            var existingRows = await LoadSkillFileRowsAsync(assistantId, skill.Name, cancellationToken);
            ReplaceFiles(snapshot, assistantId, skill.Name, existingRows);
            await _context.SaveChangesAsync(cancellationToken);
            await SyncPinAsync(assistantId, skill, snapshot, manifest, displayOrder, cancellationToken);

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        });
    }

    private async Task<(Skill Skill, SkillVersion Snapshot)> ResolveSnapshotAsync(
        string skillName,
        int? version,
        CancellationToken cancellationToken)
    {
        var skill = await _context.Skills
            .Include(s => s.Versions)
            .ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(s => s.Name == skillName, cancellationToken)
            ?? throw new SkillNotFoundException(skillName);

        var snapshot = version is null
            ? skill.CurrentSnapshot()
            : skill.Versions.FirstOrDefault(v => v.Version == version);

        if (snapshot is not null)
        {
            return (skill, snapshot);
        }

        if (version is null)
        {
            throw new SkillNoVersionsException(skillName);
        }

        throw new InvalidOperationException($"Skill '{skillName}' has no version {version}.");
    }

    /// <summary>Deletes the assistant's current rows for the skill and inserts the snapshot's
    /// files under the assistant convention Skills/&lt;name&gt;/&lt;packagePath&gt;.</summary>
    private void ReplaceFiles(
        SkillVersion snapshot,
        Guid assistantId,
        string skillName,
        List<AssistantFile> existingRows)
    {
        if (existingRows.Count > 0)
        {
            _context.AssistantFiles.RemoveRange(existingRows);
        }

        var now = DateTime.UtcNow;
        foreach (var file in snapshot.Files)
        {
            _context.AssistantFiles.Add(new AssistantFile
            {
                AssistantId = assistantId,
                FolderKind = SkillFolderKind,
                RelativePath = $"Skills/{skillName}/{file.RelativePath}",
                ContentBytes = file.ContentBytes,
                ContentType = file.ContentType,
                Created = now,
            });
        }
    }

    private async Task SyncPinAsync(
        Guid assistantId,
        Skill skill,
        SkillVersion snapshot,
        SkillFile manifest,
        int displayOrder,
        CancellationToken cancellationToken)
    {
        var frontmatter = SkillFrontmatter.Parse(
            System.Text.Encoding.UTF8.GetString(manifest.ContentBytes!));
        var hash = SkillContentHash.Compute(manifest.ContentBytes!);
        var now = DateTime.UtcNow;

        var meta = await _context.AssistantSkillMetas
            .FirstOrDefaultAsync(
                m => m.AssistantId == assistantId && m.SkillName == frontmatter.Name,
                cancellationToken);

        if (meta is null)
        {
            meta = new AssistantSkillMeta
            {
                AssistantId = assistantId,
                SkillName = frontmatter.Name,
                Created = now,
            };
            _context.AssistantSkillMetas.Add(meta);
        }

        meta.Description = frontmatter.Description;
        meta.Enabled = frontmatter.Enabled;
        meta.DisplayOrder = displayOrder;
        meta.ContentHash = hash;
        meta.SkillId = skill.Id;
        meta.CatalogVersion = snapshot.Version;
        meta.Updated = now;
        await _context.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<AssistantFile>> LoadSkillFileRowsAsync(
        Guid assistantId,
        string skillName,
        CancellationToken cancellationToken)
    {
        var folderKey = $"skills/{skillName}".ToLowerInvariant();
        var rows = await _context.AssistantFiles
            .Where(f => f.AssistantId == assistantId && f.FolderKind == SkillFolderKind)
            .ToListAsync(cancellationToken);

        return rows
            .Where(f => string.Equals(
                SkillPathSafety.SkillFolderKey(f.RelativePath)?.ToLowerInvariant(),
                folderKey,
                StringComparison.Ordinal))
            .ToList();
    }

    private async Task<int> NextDisplayOrderAsync(
        Guid assistantId,
        CancellationToken cancellationToken)
    {
        var orders = await _context.AssistantSkillMetas
            .Where(m => m.AssistantId == assistantId)
            .Select(m => m.DisplayOrder)
            .ToListAsync(cancellationToken);
        return orders.Count == 0 ? 0 : orders.Max() + 1;
    }

    private async Task<AssistantSkillDto> BuildDtoAsync(
        Guid assistantId,
        string skillName,
        CancellationToken cancellationToken)
    {
        var files = await _context.AssistantFiles
            .Where(f => f.AssistantId == assistantId && f.FolderKind == SkillFolderKind)
            .ToListAsync(cancellationToken);
        var metas = await _context.AssistantSkillMetas
            .Where(m => m.AssistantId == assistantId)
            .ToListAsync(cancellationToken);

        var catalogVersions = await CatalogVersionLookup.ResolveForAsync(_context, metas, cancellationToken);
        var skills = SkillDtoBuilder.BuildFromAssistantFiles(
            files,
            metas,
            catalogCurrentVersions: catalogVersions);
        return skills.FirstOrDefault(s => string.Equals(
                s.Name,
                skillName,
                StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Skill '{skillName}' could not be read back after install.");
    }
}
