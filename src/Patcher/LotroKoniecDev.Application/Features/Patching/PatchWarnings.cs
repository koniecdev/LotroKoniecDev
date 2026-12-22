namespace LotroKoniecDev.Application.Features.Patching;

/// <summary>
/// The warnings of one patch run, as a count plus a few examples per category. A hand-made file, or our own
/// file on another game version, can put the same warning on every row (ADR-0047, #1716). Both users of
/// <see cref="PatchSummaryResponse.Warnings"/> handle the list one entry at a time (<c>patch</c> prints it,
/// <see cref="PatchIfNeededService"/> logs it), so the limit belongs here and not in either of them.
/// </summary>
internal sealed class PatchWarnings
{
    /// <summary>The same limit the parser uses.</summary>
    private const int MaxExamples = 100;

    private readonly List<Category> _categories = [];

    /// <summary>Adds every category that has a warning, in the order the categories were created.</summary>
    public void AddTo(List<string> warnings)
    {
        foreach (Category category in _categories.Where(category => category.Count > 0))
        {
            category.AddTo(warnings);
        }
    }

    /// <summary>One kind of warning. It joins its owner when it is created, so its count is always printed.</summary>
    internal sealed class Category
    {
        private readonly Func<int, int, string> _describeTotal;
        private readonly List<string> _examples = [];
        private int _exampleCount;
        private int? _lastFileId;

        public int Count { get; private set; }

        public void Add(string example)
        {
            Count++;
            AddExample(example);
        }

        /// <summary>
        /// For a warning about the row's file, which every row of that file repeats. The parser sorts the rows by
        /// file, so a file is new when it differs from the last one.
        /// </summary>
        public void AddForFile(int fileId, string example)
        {
            Count++;

            if (fileId == _lastFileId)
            {
                return;
            }

            _lastFileId = fileId;
            AddExample(example);
        }

        public void AddTo(List<string> warnings)
        {
            warnings.Add(_describeTotal(Count, _exampleCount));
            warnings.AddRange(_examples);

            if (_exampleCount > _examples.Count)
            {
                warnings.Add($"... and {_exampleCount - _examples.Count} more (only the first {MaxExamples} are listed).");
            }
        }

        /// <param name="owner">The warnings of the run this category belongs to.</param>
        /// <param name="describeTotal">
        /// Gets how often the warning came up and how many different examples that gave. The second number is the
        /// number of files when the category is filled by <see cref="AddForFile"/>.
        /// </param>
        public Category(PatchWarnings owner, Func<int, int, string> describeTotal)
        {
            _describeTotal = describeTotal;
            owner._categories.Add(this);
        }

        private void AddExample(string example)
        {
            _exampleCount++;

            if (_examples.Count < MaxExamples)
            {
                _examples.Add(example);
            }
        }
    }
}
