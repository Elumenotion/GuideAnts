using GuideAntsApi.Models.Guides;

namespace GuideAntsApi.Services.Guides;

public interface IGuideExportImportService
{
    Task<byte[]> ExportGuideAsync(Guid? teamId, Guid guideId);
    Task<ImportGuideResultDto> ImportGuideAsync(Guid? teamId, Stream zipStream);
    Task<ImportPreviewDto> PreviewImportAsync(Stream zipStream);

    Task<byte[]> ExportAssistantAsync(Guid? teamId, Guid assistantId);
    Task<ImportGuideResultDto> ImportAssistantAsync(Guid? teamId, Stream zipStream);
}
