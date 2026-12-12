using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevitMCPCommandSet.Utils
{
    /// <summary>
    /// Dismisses Revit warnings inside a batch transaction and keeps their text
    /// for the response, so a warning never turns into a modal dialog.
    /// </summary>
    public class BatchWarningCollector : IFailuresPreprocessor
    {
        public List<string> Warnings { get; } = new List<string>();

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
            {
                if (failure.GetSeverity() == FailureSeverity.Warning)
                {
                    Warnings.Add(failure.GetDescriptionText());
                    accessor.DeleteWarning(failure);
                }
            }

            return FailureProcessingResult.Continue;
        }
    }

    public static class BatchFailure
    {
        public static void Attach(Transaction transaction, BatchWarningCollector collector)
        {
            FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(collector);
            transaction.SetFailureHandlingOptions(options);
        }
    }
}
