namespace Sankrav.Garage.Application.Abstractions.Notifications;

/// <summary>
/// The templates published to Garage, as saved in Garage's own database when the API started. Reading them never
/// contacts Messages. A template published later appears after the next start.
/// </summary>
public interface IMessageTemplateCatalog
{
    Task<IReadOnlyList<MessageTemplate>> ListAsync(CancellationToken cancellationToken);
}
