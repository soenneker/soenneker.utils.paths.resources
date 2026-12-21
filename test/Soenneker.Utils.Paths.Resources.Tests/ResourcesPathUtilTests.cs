using Soenneker.Tests.HostedUnit;

namespace Soenneker.Utils.Paths.Resources.Tests;

[ClassDataSource<Host>(Shared = SharedType.PerTestSession)]
public sealed class ResourcesPathUtilTests : HostedUnitTest
{
    public ResourcesPathUtilTests(Host host) : base(host)
    {
    }

    [Test]
    public async System.Threading.Tasks.ValueTask Cached_root_resolves_nested_files_and_rejects_traversal(System.Threading.CancellationToken cancellationToken)
    {
        var util = Resolve<Abstract.IResourcesPathUtil>(true);
        string root = await util.Get(cancellationToken);
        string nested = await util.GetResourceFilePath("nested/sample.txt", cancellationToken);
        if (!System.IO.Path.IsPathFullyQualified(root) || nested != System.IO.Path.Combine(root, "nested", "sample.txt"))
            throw new System.InvalidOperationException("Unexpected resource location.");

        foreach (string name in new[] { "file.txt", "file.txt", "FILE.txt", "next.txt", "file.txt" })
        {
            string actual = await util.GetResourceFilePath(name, cancellationToken);
            if (actual != System.IO.Path.Combine(root, name))
                throw new System.InvalidOperationException("A different resource path was reused.");
        }

        try
        {
            await util.GetResourceFilePath("../outside.txt", cancellationToken);
        }
        catch (System.InvalidOperationException)
        {
            return;
        }

        throw new System.InvalidOperationException("Path outside the resource root was accepted.");
    }
}
