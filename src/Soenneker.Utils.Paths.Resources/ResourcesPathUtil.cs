using Soenneker.Atomics.Strings;
using Soenneker.Extensions.String;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.Paths.Resources.Abstract;
using Soenneker.Utils.Paths.Data;
using Soenneker.Utils.Runtime;
using System;
using System.Diagnostics.Contracts;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Utils.Paths.Resources;

/// <inheritdoc cref="IResourcesPathUtil" />
public sealed class ResourcesPathUtil : IResourcesPathUtil
{
    private const string _resourcesFolderName = "Resources";
    private const string _overrideEnv = "RESOURCES_DIR";

    private readonly IDirectoryUtil _directoryUtil;
    private readonly AtomicString _cached = new();
    private string? _lastPath;

    public ResourcesPathUtil(IDirectoryUtil directoryUtil)
    {
        _directoryUtil = directoryUtil;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<string> Get(CancellationToken cancellationToken = default)
    {
        string? cached = _cached.Get();
        return cached is not null ? new ValueTask<string>(cached) : GetSlow(cancellationToken);
    }

    private async ValueTask<string> GetSlow(CancellationToken cancellationToken)
    {
        string resolved = await Resolve(cancellationToken)
            .NoSync();

        if (_cached.TrySet(resolved))
            return resolved;

        return _cached.Get()!;
    }

    public ValueTask<string> GetResourceFilePath(string fileName, CancellationToken cancellationToken = default)
    {
        string? root = _cached.Get();
        if (root is null)
            return GetResourceFilePathSlow(fileName, cancellationToken);

        try
        {
            return ValueTask.FromResult(ResolveFilePath(root, fileName));
        }
        catch (Exception ex)
        {
            return ValueTask.FromException<string>(ex);
        }
    }

    private async ValueTask<string> GetResourceFilePathSlow(string fileName, CancellationToken cancellationToken)
    {
        string root = await GetSlow(cancellationToken).NoSync();
        return ResolveFilePath(root, fileName);
    }

    private string ResolveFilePath(string root, string fileName)
    {
        bool rootEndsInSeparator = System.IO.Path.EndsInDirectorySeparator(root);
        int offset = root.Length + (rootEndsInSeparator ? 0 : 1);
        string? previous = Volatile.Read(ref _lastPath);
        if (previous != null && fileName != null && previous.Length - offset == fileName.Length &&
            previous.AsSpan(offset).SequenceEqual(fileName))
            return previous;

        string candidate = System.IO.Path.GetFullPath(fileName!, root);
        StringComparison comparison = RuntimeUtil.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (!candidate.StartsWith(root, comparison) ||
            (!rootEndsInSeparator && (candidate.Length <= root.Length || candidate[root.Length] != System.IO.Path.DirectorySeparatorChar)))
            throw new InvalidOperationException("The resource file path must remain inside the Resources directory");

        // Only reuse exact normalized suffixes under the immutable root. Short names can expand differently over time.
        if (candidate.Length <= 1024 && candidate.Length - offset == fileName!.Length &&
            candidate.AsSpan(offset).SequenceEqual(fileName) && !candidate.Contains('~'))
            Volatile.Write(ref _lastPath, candidate);

        return candidate;
    }

    private async ValueTask<string> Resolve(CancellationToken cancellationToken)
    {
        // 1) Explicit override
        string? overrideDir = Environment.GetEnvironmentVariable(_overrideEnv);
        if (overrideDir.HasContent() && await _directoryUtil.Exists(overrideDir, cancellationToken)
                                                            .NoSync())
            return NormalizeOnce(overrideDir);

        // Every resolved resource root is absolute, including the last-resort fallback.
        string baseResources = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, _resourcesFolderName));
        if (await _directoryUtil.Exists(baseResources, cancellationToken)
                                .NoSync())
            return baseResources;

        if (DataPathResolver.GetFlyDataDirectory() is string flyData)
        {
            string flyResources = System.IO.Path.Combine(flyData, _resourcesFolderName);
            if (await _directoryUtil.Exists(flyResources, cancellationToken).NoSync())
                return flyResources;
        }

        // Azure Functions/App Service
        bool azure = RuntimeUtil.IsAzureFunction || RuntimeUtil.IsAzureAppService;
        if (azure)
        {
            string? home = Environment.GetEnvironmentVariable("HOME");
            if (home.HasContent())
            {
                string azureResources = System.IO.Path.Combine(home, "site", "wwwroot", _resourcesFolderName);
                if (await _directoryUtil.Exists(azureResources, cancellationToken)
                                        .NoSync())
                    return NormalizeOnce(azureResources);
            }
        }

        string cwd = _directoryUtil.GetWorkingDirectory();
        string? workspaceRoot = null;
        if (RuntimeUtil.IsGitHubAction)
        {
            string? workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
            if (workspace.HasContent() && await _directoryUtil.Exists(workspace, cancellationToken).NoSync())
                workspaceRoot = NormalizeOnce(workspace);
        }

        // Walk the entire ancestor chain once. An ancestor workspace is checked in order.
        string? found = await FindUpForDirectory(cwd, _resourcesFolderName, cancellationToken).NoSync();
        if (found is not null)
            return found;

        if (workspaceRoot is not null)
        {
            string repoResources = System.IO.Path.Combine(workspaceRoot, _resourcesFolderName);
            if (await _directoryUtil.Exists(repoResources, cancellationToken).NoSync())
                return repoResources;
        }

        if (!azure)
        {
            string? home = Environment.GetEnvironmentVariable("HOME");
            if (home.HasContent())
            {
                string homeResources = System.IO.Path.Combine(home, "site", "wwwroot", _resourcesFolderName);
                if (await _directoryUtil.Exists(homeResources, cancellationToken).NoSync())
                    return NormalizeOnce(homeResources);
            }
        }

        return baseResources;
    }

    private async ValueTask<string?> FindUpForDirectory(string startDir, string targetName, CancellationToken cancellationToken)
    {
        // Normalize once up front.
        string current = NormalizeOnce(startDir);

        while (true)
        {
            string candidate = System.IO.Path.Combine(current, targetName);

            if (await _directoryUtil.Exists(candidate, cancellationToken)
                                    .NoSync())
                return candidate;

            // GetDirectoryName is already "normalized enough" for upward traversal.
            string? parent = System.IO.Path.GetDirectoryName(current);
            if (parent is null)
                return null;

            // Avoid re-full-pathing every time; just trim the trailing separator if present.
            current = System.IO.Path.TrimEndingDirectorySeparator(parent);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string NormalizeOnce(string path)
    {
        // FullPath once + trim once.
        string full = System.IO.Path.GetFullPath(path);
        return System.IO.Path.TrimEndingDirectorySeparator(full);
    }
}
