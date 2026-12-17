namespace HookLedger.Domain.Signatures;

internal static class Hex
{
    /// <summary>Decodes a hex string, returning false for anything that isn't valid hex.</summary>
    public static bool TryDecode(string value, out byte[] bytes)
    {
        bytes = [];
        if (value.Length == 0 || value.Length % 2 != 0)
        {
            return false;
        }

        var buffer = new byte[value.Length / 2];
        var status = Convert.FromHexString(value, buffer, out _, out var written);
        if (status != System.Buffers.OperationStatus.Done || written != buffer.Length)
        {
            return false;
        }

        bytes = buffer;
        return true;
    }
}
