namespace FreeTimePlanner.Client.Services;

public sealed record CloudRecord(string Kind, string Id, object Payload);
public interface ICloudRecords
{
    IDisposable? BeginOperation() => null;
    Task<IReadOnlyList<T>> LoadAsync<T>(string kind);
    Task SaveAsync<T>(string kind, string id, T value);
    Task SaveBatchAsync(IEnumerable<CloudRecord> records);
    Task DeleteAsync(string kind, string id);
}
