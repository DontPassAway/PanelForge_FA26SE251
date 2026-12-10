using System.ComponentModel.DataAnnotations;
using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Users.Commands.UpdateUserProfile;
using PanelForge.Application.Features.Users.Models;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Users;

public class UpdateUserProfileCommandHandlerTests
{
    private readonly Mock<IPanelForgeDbContext> _dbContextMock;

    public UpdateUserProfileCommandHandlerTests()
    {
        _dbContextMock = new Mock<IPanelForgeDbContext>();
    }

    [Fact]
    public async Task Handle_UserNotFound_ShouldReturnNull()
    {
        // Arrange
        var users = new List<User>();
        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));

        var handler = new UpdateUserProfileCommandHandler(_dbContextMock.Object);
        var command = new UpdateUserProfileCommand(
            TargetUserId: Guid.NewGuid(),
            TargetFirebaseUid: string.Empty,
            CurrentUserIdStr: string.Empty,
            CurrentUserFirebaseUid: string.Empty,
            IsAdmin: false,
            Username: "New Name",
            PhoneNumber: "0911223344",
            Avatar: "https://avatar.com/pic.png");

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task Handle_Unauthorized_ShouldThrowUnauthorizedAccessException()
    {
        // Arrange
        var user = User.Create("user@test.com", "Old Name");
        var users = new List<User> { user };
        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));

        var handler = new UpdateUserProfileCommandHandler(_dbContextMock.Object);
        var command = new UpdateUserProfileCommand(
            TargetUserId: user.Id,
            TargetFirebaseUid: null,
            CurrentUserIdStr: Guid.NewGuid().ToString(), // different user
            CurrentUserFirebaseUid: "different-uid",
            IsAdmin: false,
            Username: "New Name",
            PhoneNumber: null,
            Avatar: null);

        // Act
        var act = async () => await handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<UnauthorizedAccessException>()
            .WithMessage("*không có quyền chỉnh sửa*");
    }

    [Fact]
    public async Task Handle_OwnerUpdate_ShouldUpdateProfileAndReturnDto()
    {
        // Arrange
        var user = User.Create("user@test.com", "Old Name");
        var users = new List<User> { user };
        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(users));
        _dbContextMock.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var handler = new UpdateUserProfileCommandHandler(_dbContextMock.Object);
        var command = new UpdateUserProfileCommand(
            TargetUserId: user.Id,
            TargetFirebaseUid: string.Empty,
            CurrentUserIdStr: user.Id.ToString(),
            CurrentUserFirebaseUid: string.Empty,
            IsAdmin: false,
            Username: "Updated Name",
            PhoneNumber: "0999888777",
            Avatar: "https://img.com/avatar.jpg");

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Username.Should().Be("Updated Name");
        result.PhoneNumber.Should().Be("0999888777");
        result.Avatar.Should().Be("https://img.com/avatar.jpg");
        user.FullName.Should().Be("Updated Name");
        _dbContextMock.Verify(db => db.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(null, "0123456789")]
    [InlineData("", null)]
    public async Task Handle_PhoneNumber_NullKeepsAndEmptyClears(string? sent, string? expected)
    {
        var user = User.Create("user@test.com", "Name", phoneNumber: "0123456789");
        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { user }));

        var result = await new UpdateUserProfileCommandHandler(_dbContextMock.Object).Handle(
            new UpdateUserProfileCommand(user.Id, null, string.Empty, user.Id.ToString(), "Name", null, sent),
            CancellationToken.None);

        result!.PhoneNumber.Should().Be(expected);
    }

    [Fact]
    public async Task Handle_AdminProfile_ShouldBeRejected()
    {
        var admin = User.Create("admin@test.com", "Admin", role: SystemRole.Admin);
        _dbContextMock.Setup(db => db.Users).Returns(DbSetMockHelper.CreateDbSetMock(new List<User> { admin }));

        var act = () => new UpdateUserProfileCommandHandler(_dbContextMock.Object).Handle(
            new UpdateUserProfileCommand(admin.Id, null, string.Empty, admin.Id.ToString(), "New", null, IsAdmin: true),
            CancellationToken.None);

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
        admin.FullName.Should().Be("Admin");
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("+84 90 123 4567", true)]
    [InlineData("0900000005", true)]
    [InlineData("abc", false)]
    public void Request_PhoneNumber_Validation(string phone, bool valid)
    {
        var request = new UpdateUserProfileRequest { Username = "Name", PhoneNumber = phone };
        Validator.TryValidateObject(request, new ValidationContext(request), null, validateAllProperties: true)
            .Should().Be(valid);
    }
}
