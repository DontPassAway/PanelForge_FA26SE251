using System.Security.Claims;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using PanelForge.API.Controllers;
using PanelForge.Application.Features.Users.Models;
using PanelForge.Application.Features.Users.Queries.GetUserProfile;
using Xunit;

namespace PanelForge.UnitTests.API;

public class UsersControllerProfileAccessTests
{
    private static readonly Guid TargetId = Guid.NewGuid();

    private static async Task<int?> GetByIdAs(Guid callerId, string role)
    {
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<GetUserProfileQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserProfileDto(TargetId, null, "Name", "a@b.c", null, "0900000005", true, "User", DateTime.UtcNow));
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, callerId.ToString()), new Claim(ClaimTypes.Role, role)], "test");
        var controller = new UsersController(sender.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
        return ((ObjectResult)await controller.GetById(TargetId, CancellationToken.None)).StatusCode;
    }

    [Fact]
    public async Task GetById_Owner_IsAllowed() =>
        (await GetByIdAs(TargetId, "User")).Should().Be(StatusCodes.Status200OK);

    [Fact]
    public async Task GetById_Admin_IsAllowed() =>
        (await GetByIdAs(Guid.NewGuid(), "Admin")).Should().Be(StatusCodes.Status200OK);

    [Fact]
    public async Task GetById_OtherUser_IsForbidden() =>
        (await GetByIdAs(Guid.NewGuid(), "User")).Should().Be(StatusCodes.Status403Forbidden);
}
