using MediatR;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Users.Commands.SetMyAvatar;

namespace PanelForge.Application.Features.Users.Queries.GetUserAvatar;

/// <summary>Mở ảnh đại diện đã tải lên; null nếu không có.</summary>
public sealed record GetUserAvatarQuery(Guid UserId, string Sha256) : IRequest<Stream?>;

public sealed class GetUserAvatarQueryHandler(IAssetStorage storage) : IRequestHandler<GetUserAvatarQuery, Stream?>
{
    public Task<Stream?> Handle(GetUserAvatarQuery query, CancellationToken ct) =>
        storage.OpenReadAsync(SetMyAvatarCommandHandler.StorageKey(query.UserId, query.Sha256), ct);
}
