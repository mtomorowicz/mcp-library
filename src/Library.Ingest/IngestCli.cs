using System.CommandLine;
using Library.Ingest.Commands;

namespace Library.Ingest;

public static class IngestCli
{
    public static RootCommand Build(IServiceProvider services)
    {
        var root = new RootCommand("mcp-library ingest: convert books to Markdown and index them for search.");
        root.Add(InitCommand.Create(services));
        root.Add(GpusCommand.Create(services));
        root.Add(AddCommand.Create(services));
        root.Add(ConvertCommand.Create(services));
        root.Add(ResplitCommand.Create(services));
        root.Add(IndexCommand.Create(services));
        root.Add(IndexCommand.CreateReindex(services));
        root.Add(StatusCommand.Create(services));
        root.Add(SearchCommand.Create(services));
        root.Add(GenerateIndexCommand.Create(services));
        root.Add(RemoveCommand.Create(services));
        root.Add(EvalCommand.Create(services));
        root.Add(UsageCommand.Create(services));
        root.Add(WorkerCommand.Create(services));
        root.Add(MdnsCommand.Create(services));
        return root;
    }
}
