namespace SWPdm.Sample.Services;

public sealed class NativeReferenceCacheConflictException() : InvalidOperationException(
    "原生參照快取含有互相衝突的目標，無法安全建立套件或新版。請保留本機檔案，先確認工作副本的正確參照後再預檢；不要直接修改 Vault 原檔。");

public static class NativeReferenceCache
{
    public static Dictionary<string, string> ValidateChanges(IReadOnlyList<string> original, IReadOnlyList<string> updated)
    {
        if (original.Count != updated.Count) throw new InvalidOperationException("Native changed-reference arrays differ.");
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < original.Count; i++) {
            if (string.IsNullOrWhiteSpace(original[i]) || string.IsNullOrWhiteSpace(updated[i]))
                throw new InvalidOperationException("Native changed-reference evidence contains an empty path.");
            if (result.TryGetValue(original[i], out string? prior) && !prior.Equals(updated[i], StringComparison.OrdinalIgnoreCase))
                throw new NativeReferenceCacheConflictException();
            result[original[i]] = updated[i];
        }
        return result;
    }
}
