using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Users.Commands.SetMyAvatar;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Users;

public class SetMyAvatarCommandHandlerTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private readonly Mock<IAssetStorage> _storage = new();

    private Task<Result<string>> Run(User user, byte[] content)
    {
        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(d => d.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { user }));
        var thumbnailer = new Mock<IImageThumbnailer>();
        thumbnailer.Setup(t => t.CreateWebp(It.IsAny<Stream>(), It.IsAny<int>())).Returns([9, 9, 9]);
        return new SetMyAvatarCommandHandler(db.Object, _storage.Object, thumbnailer.Object)
            .Handle(new SetMyAvatarCommand(user.Id, null, content, "https://api.test"), CancellationToken.None);
    }

    private void VerifyNothingSaved() => _storage.Verify(s => s.SaveAsync(
        It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<AssetObjectInfo?>(), It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task ValidImage_IsStoredAsWebp_AndKeepsOtherFields()
    {
        var user = User.Create("a@test.com", "Name", phoneNumber: "0900000005");

        var result = await Run(user, Png);

        result.IsSuccess.Should().BeTrue();
        user.AvatarUrl.Should().Be(result.Value).And.StartWith($"https://api.test/api/users/{user.Id}/avatar/");
        user.PhoneNumber.Should().Be("0900000005");
        _storage.Verify(s => s.SaveAsync(
            It.Is<string>(k => k.StartsWith($"avatars/{user.Id:N}/")), new byte[] { 9, 9, 9 },
            It.Is<AssetObjectInfo?>(i => i!.ContentType == "image/webp"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NonImage_IsRejected()
    {
        (await Run(User.Create("a@test.com", "Name"), "<svg/>"u8.ToArray())).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task TooLarge_IsRejected()
    {
        (await Run(User.Create("a@test.com", "Name"), new byte[SetMyAvatarCommandHandler.MaxBytes + 1]))
            .ErrorCode.Should().Be(ResultErrorCodes.FileTooLarge);
        VerifyNothingSaved();
    }

    [Fact]
    public async Task Admin_IsRejected()
    {
        (await Run(User.Create("a@test.com", "Admin", role: SystemRole.Admin), Png)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        VerifyNothingSaved();
    }
}
