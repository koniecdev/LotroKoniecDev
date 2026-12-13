using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.Domain.Core.Errors;

public static partial class DomainErrors
{
    /// <summary>The settings and the patch state of an older install of the desktop app (#1707).</summary>
    public static class OldInstallData
    {
        public const string NotCopiedCode = "OldInstallData.NotCopied";

        public static Error NotCopied(string failures) =>
            Error.IoError(NotCopiedCode, $"Files of the older install were not copied: {failures}");
    }
}
