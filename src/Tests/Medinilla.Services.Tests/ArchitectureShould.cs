using System.Xml.Linq;

namespace Medinilla.Services.Tests;

public class ArchitectureShould
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Fact]
    public void KeepKernelModulesGatewayAndTransportsSeparated()
    {
        var projects = LoadProjects();
        var modules = projects
            .Where(project => IsModule(project.Name))
            .ToList();

        Assert.True(
            modules.Count > 0,
            "No project matching Medinilla.Core.Ocpp* was found under src/Core.");

        var violations = new List<string>();

        foreach (var project in projects.Where(project =>
                     project.Name is "Medinilla.Core" or "Medinilla.Core.Abstractions"))
        {
            foreach (var reference in project.References.Where(reference =>
                         IsModule(reference.Name) ||
                         IsAdapter(reference.Name) ||
                         IsTransport(reference.Name) ||
                         IsHost(reference.Path)))
            {
                violations.Add($"{project.Name} references {reference.Name}.");
            }
        }

        foreach (var module in modules)
        {
            foreach (var reference in module.References.Where(reference =>
                         IsModule(reference.Name) && !string.Equals(reference.Name, module.Name, StringComparison.Ordinal)))
            {
                violations.Add($"{module.Name} references module {reference.Name}.");
            }
        }

        foreach (var project in projects.Where(project =>
                     project.Name == "Medinilla.Gateway" || IsTransport(project.Name)))
        {
            foreach (var reference in project.References.Where(reference => IsModule(reference.Name)))
            {
                violations.Add($"{project.Name} references module {reference.Name}.");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static List<Project> LoadProjects()
    {
        var coreDirectory = Path.Combine(RepoRoot, "src", "Core");
        var servicesDirectory = Path.Combine(RepoRoot, "src", "Services");

        var projectFiles = Directory.EnumerateFiles(coreDirectory, "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(servicesDirectory, "*.csproj", SearchOption.AllDirectories));

        return projectFiles
            .Select(path =>
            {
                var references = XDocument.Load(path)
                    .Descendants()
                    .Where(element => element.Name.LocalName == "ProjectReference")
                    .Select(element => element.Attribute("Include")?.Value)
                    .Where(include => !string.IsNullOrWhiteSpace(include))
                    .Select(include => Path.GetFullPath(Path.Combine(
                        Path.GetDirectoryName(path)!,
                        include!.Replace('\\', Path.DirectorySeparatorChar))))
                    .Select(referencePath => new ProjectReference(
                        Path.GetFileNameWithoutExtension(referencePath),
                        referencePath))
                    .ToList();

                return new Project(Path.GetFileNameWithoutExtension(path), path, references);
            })
            .ToList();
    }

    private static bool IsModule(string name) =>
        name.StartsWith("Medinilla.Core.Ocpp", StringComparison.Ordinal);

    private static bool IsAdapter(string name) =>
        name.StartsWith("Medinilla.Adapters.", StringComparison.Ordinal);

    private static bool IsTransport(string name) =>
        name.StartsWith("Medinilla.Transport.", StringComparison.Ordinal);

    private static bool IsHost(string path)
    {
        var servicesDirectory = Path.Combine(RepoRoot, "src", "Services") + Path.DirectorySeparatorChar;
        return path.StartsWith(servicesDirectory, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "Medinilla.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root from the test output directory.");
    }

    private sealed record Project(string Name, string Path, IReadOnlyList<ProjectReference> References);

    private sealed record ProjectReference(string Name, string Path);
}
