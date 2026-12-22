namespace Codalus.Data.Host.Engines;

/// <summary>
/// A reader whose rows are documents: the data host keeps each row's whole document for the JSON pane beside the grid
/// (M70b). <see cref="CurrentJson"/> is the shell's JSON of the row just read, <see cref="CurrentExtendedJson"/> the
/// same document as JSON other tools read (MongoDB's relaxed Extended JSON), for an export.
/// </summary>
internal interface IDocumentReader
{
    string CurrentJson { get; }

    string CurrentExtendedJson { get; }
}
