namespace EntityGraphDemo;

internal static class CorpusFiles
{
    internal static IReadOnlyList<string> TextDocuments(string folder)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException("The approved document folder does not exist.");
        var files = Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly)
            .Where(file => Path.GetExtension(file).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0) throw new ArgumentException("The approved folder contains no top-level .txt documents.");
        foreach (string file in files)
            if (new FileInfo(file).LinkTarget is not null || new FileInfo(file).Length == 0)
                throw new ArgumentException($"Document '{Path.GetFileName(file)}' is a link or an empty file; no documents were uploaded.");
        return files;
    }
}
