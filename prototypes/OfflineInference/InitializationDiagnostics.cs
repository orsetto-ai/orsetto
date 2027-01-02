using Microsoft.AI.Foundry.Local;

internal static class InitializationDiagnostics
{
    internal static async Task CreateAsync(Func<Task> create, Dictionary<string, double> result)
    {
        try
        {
            await create();
        }
        catch (FoundryLocalException failure)
        {
            result["sdk_error_category"] = failure.ErrorCode switch
            {
                null => 0,
                FoundryLocalErrorCode.Ok => 1,
                FoundryLocalErrorCode.NotImplemented => 2,
                FoundryLocalErrorCode.Internal => 3,
                FoundryLocalErrorCode.InvalidArgument => 4,
                FoundryLocalErrorCode.InvalidUsage => 5,
                FoundryLocalErrorCode.OperationCancelled => 6,
                FoundryLocalErrorCode.Network => 7,
                _ => 8
            };
            if (failure.ErrorCode is null)
            {
                result["managed_error_category"] = failure.InnerException switch
                {
                    null => 0,
                    DllNotFoundException => 1,
                    EntryPointNotFoundException => 2,
                    BadImageFormatException => 3,
                    _ => 4
                };
            }
            throw;
        }
    }
}
