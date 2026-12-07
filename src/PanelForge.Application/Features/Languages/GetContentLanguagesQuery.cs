using MediatR;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Languages;

/// <param name="Code">Mã ngôn ngữ nội dung dùng ở mọi API theo <c>lang</c>.</param>
/// <param name="NativeName">Tên tự gọi của ngôn ngữ (hiện ở bộ chọn ngôn ngữ đọc).</param>
/// <param name="NameVi">Tên ngôn ngữ khi giao diện tiếng Việt.</param>
/// <param name="NameEn">Tên ngôn ngữ khi giao diện tiếng Anh.</param>
/// <param name="IsOriginal">Ngôn ngữ gốc của mọi Series (Q48c).</param>
public sealed record ContentLanguageDto(string Code, string NativeName, string NameVi, string NameEn, bool IsOriginal);

/// <summary>Danh mục ngôn ngữ nội dung (BR-34, Q48) để Web và Mobile không tự ghi cứng.</summary>
public sealed record GetContentLanguagesQuery : IRequest<IReadOnlyList<ContentLanguageDto>>;

public sealed class GetContentLanguagesQueryHandler : IRequestHandler<GetContentLanguagesQuery, IReadOnlyList<ContentLanguageDto>>
{
    private static readonly IReadOnlyDictionary<string, (string Native, string Vi, string En)> Names =
        new Dictionary<string, (string, string, string)>
        {
            [ContentLanguages.Vietnamese] = ("Tiếng Việt", "Tiếng Việt", "Vietnamese"),
            [ContentLanguages.English] = ("English", "Tiếng Anh", "English"),
            [ContentLanguages.Japanese] = ("日本語", "Tiếng Nhật", "Japanese"),
        };

    public static readonly IReadOnlyList<ContentLanguageDto> Catalog = ContentLanguages.All
        .Select(code => new ContentLanguageDto(
            code, Names[code].Native, Names[code].Vi, Names[code].En, code == ContentLanguages.Original))
        .ToList();

    public Task<IReadOnlyList<ContentLanguageDto>> Handle(GetContentLanguagesQuery request, CancellationToken ct) =>
        Task.FromResult(Catalog);
}
