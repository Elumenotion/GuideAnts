using System.Security.Claims;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.HuggingFace;
using GuideAntsApi.Services.LlamaCpp;
using GuideAntsApi.Services.LlamaCpp.LocalModelOnboarding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using GuideAntsApi.Tests.TestUtils;

namespace GuideAntsApi.Tests.Services.LlamaCpp;

[TestClass]
public sealed class LocalModelOperationStarterTests
{
    [TestMethod]
    public async Task CreateCuratedInstallOperation_SetsStartedByFromPrincipal()
    {
        var u = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, u.ToString())], "test"));

        var operation = await CreateService(principal).CreateCuratedInstallOperationAsync(Input());

        operation.StartedByUserId.Should().Be(u);
    }

    [TestMethod]
    public async Task CreateCuratedInstallOperation_NullPrincipal_LeavesStartedByNull()
    {
        var operation = await CreateService(null).CreateCuratedInstallOperationAsync(Input());

        operation.StartedByUserId.Should().BeNull();
    }

    private static LocalModelOperationService CreateService(ClaimsPrincipal? principal)
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"starter-{Guid.NewGuid():N}").Options);
        // InMemory does not generate rowversion values the way SQL Server does.
        db.SavingChanges += (sender, _) =>
        {
            foreach (var entry in ((DbContext)sender!).ChangeTracker.Entries<GuideAntsApi.DataModel.Models.LocalModelOperation>())
            {
                entry.Entity.RowVersion ??= [1, 0, 0, 0, 0, 0, 0, 0];
            }
        };
        var tokenResolver = new Mock<IHuggingFaceTokenResolver>();
        var userContext = new Mock<IUserContext>();
        userContext.SetupGet(x => x.Principal).Returns(principal);
        return new LocalModelOperationService(
            db,
            new Mock<ILlamaRuntimeAdminClient>(MockBehavior.Strict).Object,
            tokenResolver.Object,
            NullLogger<LocalModelOperationService>.Instance,
            userContext.Object);
    }

    private static CuratedImmutableOperationInput Input()
    {
        var chatBehavior = LlamaCatalogTestHelpers.RowOwnedChatBehaviorFields();
        return new CuratedImmutableOperationInput(
            DefinitionId: "qwen3.6-35b-a3b-mtp",
            DefinitionVersion: "2026-07-10",
            CatalogModelId: "qwen3.6-35b-a3b-mtp-local",
            CatalogDisplayName: "Qwen",
            CatalogDescription: "Curated",
            CatalogDisplayOrder: null,
            CatalogIsActive: true,
            Repository: "unsloth/Qwen3.6-35B-A3B-MTP-GGUF",
            RequestedRevision: "main",
            ResolvedRevision: "8f4c3f1a2b3c4d5e6f708192a3b4c5d6e7f8091a",
            QuantId: "q6_k_xl",
            QuantLabel: "Q6_K_XL",
            ModelFiles: ["Qwen3.6-35B-A3B-Q6_K_XL.gguf"],
            MmprojFiles: ["mmproj-F16.gguf"],
            CompanionFiles: [],
            RouterModelId: "Qwen3.6-35B-A3B-MTP-GGUF",
            TargetDirectory: "Qwen3.6-35B-A3B-MTP-GGUF",
            RouterPreset: new Dictionary<string, string> { ["ctx-size"] = "131072" },
            SamplingParametersJson: chatBehavior.Sampling,
            ReasoningChoicesJson: chatBehavior.Reasoning,
            ThinkingControlJson: chatBehavior.Thinking,
            RequestFieldsWhenToolsPresentJson: chatBehavior.RequestFields,
            CombineSystemAndDeveloperMessages: chatBehavior.Combine,
            ThoughtBlockPattern: chatBehavior.Thought);
    }
}
