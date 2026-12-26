using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.CanvasElements.Common;

internal static class CanvasWriteFailure
{
    public static Result<T> From<T>(Exception error) => Result<T>.Failure(error.Message, error switch
    {
        ConcurrentPageUpdateException => ResultErrorCodes.StaleData,
        CanvasEditException { Code: Page.ElementVersionConflictCode } => ResultErrorCodes.StaleData,
        CanvasEditException { Code: Page.MissingElementCode } => ResultErrorCodes.NotFound,
        CanvasEditException edit => edit.Code,
        _ => null
    });
}
