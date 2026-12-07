using Microsoft.Xrm.Sdk;
using Moq;
using PowerApps.CLI.Commands;
using PowerApps.CLI.Infrastructure;
using PowerApps.CLI.Models;
using PowerApps.CLI.Services;
using Xunit;

namespace PowerApps.CLI.Tests.Commands;

public class RefDataCompareCommandTests
{
    private readonly Mock<IConsoleLogger> _mockLogger;
    private readonly Mock<IDataverseClient> _mockSourceClient;
    private readonly Mock<IDataverseClient> _mockTargetClient;
    private readonly Mock<IRecordComparer> _mockComparer;
    private readonly Mock<IComparisonReporter> _mockReporter;
    private readonly Mock<IFileWriter> _mockFileWriter;
    private readonly RefDataCompareCommand _command;

    public RefDataCompareCommandTests()
    {
        _mockLogger = new Mock<IConsoleLogger>();
        _mockSourceClient = new Mock<IDataverseClient>();
        _mockTargetClient = new Mock<IDataverseClient>();
        _mockComparer = new Mock<IRecordComparer>();
        _mockReporter = new Mock<IComparisonReporter>();
        _mockFileWriter = new Mock<IFileWriter>();

        _mockSourceClient.Setup(c => c.GetEnvironmentUrl()).Returns("https://source.crm.dynamics.com");
        _mockTargetClient.Setup(c => c.GetEnvironmentUrl()).Returns("https://target.crm.dynamics.com");

        _command = new RefDataCompareCommand(
            _mockLogger.Object,
            _mockSourceClient.Object,
            _mockTargetClient.Object,
            _mockComparer.Object,
            _mockReporter.Object,
            _mockFileWriter.Object);
    }

    private void SetupConfigFile(string configPath, RefDataCompareConfig config)
    {
        _mockFileWriter.Setup(f => f.FileExists(configPath)).Returns(true);
        var json = System.Text.Json.JsonSerializer.Serialize(config);
        _mockFileWriter.Setup(f => f.ReadTextAsync(configPath)).ReturnsAsync(json);
    }

    [Fact]
    public async Task ExecuteAsync_ComparesEachTableInConfig()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "account" },
                new() { LogicalName = "contact" }
            }
        };
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(new TableComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert
        _mockSourceClient.Verify(c => c.RetrieveRecords("account", null), Times.Once);
        _mockSourceClient.Verify(c => c.RetrieveRecords("contact", null), Times.Once);
        _mockTargetClient.Verify(c => c.RetrieveRecords("account", null), Times.Once);
        _mockTargetClient.Verify(c => c.RetrieveRecords("contact", null), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_PassesRecordsToComparer()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "account", PrimaryNameField = "name", PrimaryIdField = "accountid" }
            }
        };
        SetupConfigFile("config.json", config);

        var sourceRecords = new EntityCollection();
        var targetRecords = new EntityCollection();
        _mockSourceClient.Setup(c => c.RetrieveRecords("account", null)).Returns(sourceRecords);
        _mockTargetClient.Setup(c => c.RetrieveRecords("account", null)).Returns(targetRecords);
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(new TableComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert
        _mockComparer.Verify(c => c.CompareRecords(
            "account", sourceRecords, targetRecords,
            It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), "name", "accountid"), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_GeneratesReport()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "account" }
            }
        };
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(new TableComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "output.xlsx");

        // Assert
        _mockReporter.Verify(r => r.GenerateReportAsync(
            It.IsAny<ComparisonResult>(), "output.xlsx"), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyTablesAndRelationships_Returns1()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>()
        };
        SetupConfigFile("config.json", config);

        // Act
        var result = await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert
        Assert.Equal(1, result);
    }

    [Fact]
    public async Task ExecuteAsync_WhenExceptionOccurs_Returns1()
    {
        // Arrange
        _mockFileWriter.Setup(f => f.FileExists("config.json")).Returns(false);

        // Act
        var result = await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert
        Assert.Equal(1, result);
    }

    [Fact]
    public async Task ExecuteAsync_WithRelationships_RetrievesIntersectAndRelatedEntities()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new()
                {
                    RelationshipName = "contact_leads",
                    IntersectEntity = "contactleads",
                    DisplayName = "Contact to Lead",
                    Entity1 = "contact",
                    Entity1IdField = "contactid",
                    Entity1NameField = "fullname",
                    Entity2 = "lead",
                    Entity2IdField = "leadid",
                    Entity2NameField = "fullname"
                }
            }
        };
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockComparer.Setup(c => c.CompareAssociations(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Dictionary<Guid, string>>(), It.IsAny<Dictionary<Guid, string>>()))
            .Returns(new RelationshipComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert - intersect entity retrieved from both environments
        _mockSourceClient.Verify(c => c.RetrieveRecords("contactleads", null), Times.Once);
        _mockTargetClient.Verify(c => c.RetrieveRecords("contactleads", null), Times.Once);
        // Name resolution entities retrieved from source only
        _mockSourceClient.Verify(c => c.RetrieveRecords("contact", null), Times.Once);
        _mockSourceClient.Verify(c => c.RetrieveRecords("lead", null), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_WithRelationships_CallsCompareAssociations()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new()
                {
                    RelationshipName = "contact_leads",
                    IntersectEntity = "contactleads",
                    DisplayName = "Contact to Lead",
                    Entity1 = "contact",
                    Entity1IdField = "contactid",
                    Entity2 = "lead",
                    Entity2IdField = "leadid"
                }
            }
        };
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockComparer.Setup(c => c.CompareAssociations(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Dictionary<Guid, string>>(), It.IsAny<Dictionary<Guid, string>>()))
            .Returns(new RelationshipComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert
        _mockComparer.Verify(c => c.CompareAssociations(
            "Contact to Lead",
            It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
            "contactid", "leadid",
            It.IsAny<Dictionary<Guid, string>>(), It.IsAny<Dictionary<Guid, string>>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_EmptyRelationships_SkipsRelationshipComparison()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "account" }
            },
            Relationships = new List<RefDataRelationshipConfig>()
        };
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(new TableComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert - CompareAssociations should never be called
        _mockComparer.Verify(c => c.CompareAssociations(
            It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
            It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<Dictionary<Guid, string>>(), It.IsAny<Dictionary<Guid, string>>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_RelationshipWithoutExplicitFields_CallsMetadataLookup()
    {
        // Arrange — only RelationshipName provided, no explicit entity fields
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new() { RelationshipName = "contact_leads" }
            }
        };
        SetupConfigFile("config.json", config);

        var metadata = new Microsoft.Xrm.Sdk.Metadata.ManyToManyRelationshipMetadata
        {
            IntersectEntityName = "contactleads",
            Entity1LogicalName = "contact",
            Entity1IntersectAttribute = "contactid",
            Entity2LogicalName = "lead",
            Entity2IntersectAttribute = "leadid"
        };
        _mockSourceClient.Setup(c => c.GetManyToManyRelationshipMetadata("contact_leads")).Returns(metadata);
        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockComparer.Setup(c => c.CompareAssociations(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Dictionary<Guid, string>>(), It.IsAny<Dictionary<Guid, string>>()))
            .Returns(new RelationshipComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert — metadata lookup was called, intersect entity was resolved from it
        _mockSourceClient.Verify(c => c.GetManyToManyRelationshipMetadata("contact_leads"), Times.Once);
        _mockSourceClient.Verify(c => c.RetrieveRecords("contactleads", null), Times.Once);
        _mockTargetClient.Verify(c => c.RetrieveRecords("contactleads", null), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_WithIncludeFields_PassesAllowlistToComparer()
    {
        // Arrange
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "account", IncludeFields = new List<string> { "name", "telephone1" } }
            }
        };
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(new TableComparisonResult());

        // Act
        await _command.ExecuteAsync("config.json", "report.xlsx");

        // Assert — CompareRecords was called with a non-null includeFields set containing our 2 fields
        _mockComparer.Verify(c => c.CompareRecords(
            "account",
            It.IsAny<EntityCollection>(),
            It.IsAny<EntityCollection>(),
            It.IsAny<HashSet<string>>(),
            It.Is<ISet<string>?>(s => s != null && s.Contains("name") && s.Contains("telephone1")),
            It.IsAny<string?>(),
            It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_NoIncludeFields_ExcludesOwnerId()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var excluded = await RunAndCaptureExcludeFieldsAsync(config);

        Assert.Contains("ownerid", excluded);
        Assert.Contains("createdby", excluded);
    }

    [Fact]
    public async Task ExecuteAsync_OwnerIdInIncludeFields_NotExcluded_OtherSystemFieldsStillExcluded()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "OwnerId" } }
            }
        };

        var excluded = await RunAndCaptureExcludeFieldsAsync(config);

        Assert.DoesNotContain("ownerid", excluded);
        Assert.Contains("createdby", excluded);
        Assert.Contains("owninguser", excluded);
    }

    [Fact]
    public async Task ExecuteAsync_OwnerIdIncludedButInTableExcludeFields_StillExcluded()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new()
                {
                    LogicalName = "rob_setting",
                    IncludeFields = new List<string> { "rob_name", "ownerid" },
                    ExcludeFields = new List<string> { "ownerid" }
                }
            }
        };

        var excluded = await RunAndCaptureExcludeFieldsAsync(config);

        Assert.Contains("ownerid", excluded);
    }

    [Fact]
    public async Task ExecuteAsync_OwnerIdIncludedButInGlobalExcludeFields_StillExcluded()
    {
        var config = new RefDataCompareConfig
        {
            GlobalExcludeFields = new List<string> { "ownerid" },
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "ownerid" } }
            }
        };

        var excluded = await RunAndCaptureExcludeFieldsAsync(config);

        Assert.Contains("ownerid", excluded);
    }

    [Fact]
    public async Task ExecuteAsync_OwnerIdIncludedOnOneTable_OnlyThatTableOptsIn()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "ownerid" } },
                new() { LogicalName = "rob_other" }
            }
        };

        var captured = await RunAndCaptureExcludeFieldsByTableAsync(config);

        Assert.DoesNotContain("ownerid", captured["rob_setting"]);
        Assert.Contains("ownerid", captured["rob_other"]);
    }

    [Fact]
    public async Task ExecuteAsync_NoIncludeFields_ExcludesEveryDefaultSystemField()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var excluded = await RunAndCaptureExcludeFieldsAsync(config);

        foreach (var field in SystemFields.Default)
        {
            Assert.Contains(field, excluded);
        }
        Assert.Contains("timezoneruleversionnumber", excluded);
        Assert.Contains("utcconversiontimezonecode", excluded);
    }

    [Fact]
    public async Task ExecuteAsync_ExcludeSystemFieldsFalse_NoDefaultSystemFieldInExcludeSet()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var excluded = await RunAndCaptureExcludeFieldsAsync(config);

        foreach (var field in SystemFields.Default)
        {
            Assert.DoesNotContain(field, excluded);
        }
    }

    [Fact]
    public async Task ExecuteAsync_ExcludeSystemFieldsFalse_SystemFieldsNotInExcludeSet()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var excluded = await RunAndCaptureExcludeFieldsAsync(config);

        Assert.DoesNotContain("ownerid", excluded);
        Assert.DoesNotContain("createdby", excluded);
    }

    private async Task<HashSet<string>> RunAndCaptureExcludeFieldsAsync(RefDataCompareConfig config)
    {
        var captured = await RunAndCaptureExcludeFieldsByTableAsync(config);
        return Assert.Single(captured).Value;
    }

    private async Task<Dictionary<string, HashSet<string>>> RunAndCaptureExcludeFieldsByTableAsync(RefDataCompareConfig config)
    {
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns(new EntityCollection());

        var captured = new Dictionary<string, HashSet<string>>();
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Callback<string, EntityCollection, EntityCollection, HashSet<string>, ISet<string>?, string?, string?>(
                (table, _, _, exclude, _, _, _) => captured[table] = exclude)
            .Returns(new TableComparisonResult());

        await _command.ExecuteAsync("config.json", "report.xlsx");

        return captured;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_RealComparer_OwnerIdIncluded_ReportsOwnerDifference(bool excludeSystemFields)
    {
        // End to end through the real RecordComparer: the command's exclude set must let an included
        // ownerid through, whatever excludeSystemFields says, and with no primaryIdField configured.
        // rob_settingid is the guessed primary key, so naming it adds no difference.
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = excludeSystemFields,
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "OwnerId", "rob_settingid" } }
            }
        };

        var tableResult = await RunWithRealComparerAsync(config, ownerDiffers: true);

        var difference = Assert.Single(tableResult.Differences);
        var fieldDifference = Assert.Single(difference.FieldDifferences);
        Assert.Equal("ownerid", fieldDifference.FieldName);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_OwnerIdNotIncluded_NoDifference()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var tableResult = await RunWithRealComparerAsync(config, ownerDiffers: true);

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_OwnerIdIncludedButGloballyExcludedInOtherCase_NoDifference()
    {
        var config = new RefDataCompareConfig
        {
            GlobalExcludeFields = new List<string> { "OWNERID" },
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "ownerid" } }
            }
        };

        var tableResult = await RunWithRealComparerAsync(config, ownerDiffers: true);

        Assert.False(tableResult.HasDifferences);
    }

    public static IEnumerable<object[]> DefaultSystemFieldNames()
    {
        return SystemFields.Default.Select(f => new object[] { f });
    }

    [Theory]
    [MemberData(nameof(DefaultSystemFieldNames))]
    public async Task ExecuteAsync_RealComparer_DefaultExcludeSystemFields_EveryDefaultSystemFieldIgnored(string fieldName)
    {
        // excludeSystemFields defaults to true: the command hides every default system field
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting", PrimaryIdField = "rob_settingid" } }
        };

        var tableResult = await RunWithRealComparerAsync(config, fieldName, "source-value", "target-value");

        Assert.False(tableResult.HasDifferences);
    }

    [Theory]
    [MemberData(nameof(DefaultSystemFieldNames))]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_EveryDefaultSystemFieldReported(string fieldName)
    {
        // With excludeSystemFields false nothing hides system fields: not the command, not the comparer
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting", PrimaryIdField = "rob_settingid" } }
        };

        var tableResult = await RunWithRealComparerAsync(config, fieldName, "source-value", "target-value");

        var difference = Assert.Single(tableResult.Differences);
        var fieldDifference = Assert.Single(difference.FieldDifferences);
        Assert.Equal(fieldName, fieldDifference.FieldName, ignoreCase: true);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_ReportsCreatedOnAndOwnerDifferences()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting", PrimaryIdField = "rob_settingid" } }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        var difference = Assert.Single(tableResult.Differences);
        var fieldNames = difference.FieldDifferences.Select(f => f.FieldName).OrderBy(f => f).ToList();
        Assert.Equal(new[] { "createdon", "ownerid" }, fieldNames);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_DefaultExcludeSystemFields_IgnoresCreatedOnAndOwnerDifferences()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting", PrimaryIdField = "rob_settingid" } }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_ExplicitExcludeStillHidesSystemField()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            GlobalExcludeFields = new List<string> { "CreatedOn" },
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", PrimaryIdField = "rob_settingid", ExcludeFields = new List<string> { "ownerid" } }
            }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_NoPrimaryIdField_ReportsCreatedOnAndOwnerDifferences()
    {
        // Without primaryIdField the comparer only treats <tableName>id as the primary key, so
        // ownerid is reported alongside createdon
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        var difference = Assert.Single(tableResult.Differences);
        var fieldNames = difference.FieldDifferences.Select(f => f.FieldName).OrderBy(f => f).ToList();
        Assert.Equal(new[] { "createdon", "ownerid" }, fieldNames);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_OrganizationOwnedTable_NoPrimaryIdField_OrganizationIdDiffers_NoDifference()
    {
        // Organization-owned tables carry organizationid, which differs in every environment.
        // Only <tableName>id is guessed as the primary key, so the default system-field list
        // must hide organizationid or every record would show as Modified.
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var tableResult = await RunWithRealComparerAsync(
            config,
            "organizationid",
            new EntityReference("organization", Guid.NewGuid()),
            new EntityReference("organization", Guid.NewGuid()));

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_OrganizationOwnedTable_ExcludeSystemFieldsFalse_ReportsOrganizationId()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };

        var tableResult = await RunWithRealComparerAsync(
            config,
            "organizationid",
            new EntityReference("organization", Guid.NewGuid()),
            new EntityReference("organization", Guid.NewGuid()));

        var difference = Assert.Single(tableResult.Differences);
        var fieldDifference = Assert.Single(difference.FieldDifferences);
        Assert.Equal("organizationid", fieldDifference.FieldName);
    }

    private Task<TableComparisonResult> RunWithRealComparerAsync(RefDataCompareConfig config, string fieldName, object sourceValue, object targetValue)
    {
        var id = Guid.NewGuid();
        var source = CreateSetting(id);
        source[fieldName] = sourceValue;
        var target = CreateSetting(id);
        target[fieldName] = targetValue;

        return RunWithRealComparerAsync(config, source, target);
    }

    private Task<TableComparisonResult> RunWithRealComparerCreatedOnAndOwnerDifferAsync(RefDataCompareConfig config)
    {
        var id = Guid.NewGuid();
        var source = CreateSetting(id);
        source["createdon"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        source["ownerid"] = new EntityReference("team", Guid.NewGuid());
        var target = CreateSetting(id);
        target["createdon"] = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        target["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());

        return RunWithRealComparerAsync(config, source, target);
    }

    private static Entity CreateSetting(Guid id)
    {
        var entity = new Entity("rob_setting", id);
        entity["rob_settingid"] = id;
        entity["rob_name"] = "Setting";
        return entity;
    }

    private Task<TableComparisonResult> RunWithRealComparerAsync(RefDataCompareConfig config, bool ownerDiffers)
    {
        var id = Guid.NewGuid();
        var source = CreateSetting(id);
        source["ownerid"] = new EntityReference("team", Guid.NewGuid());
        var target = CreateSetting(id);
        target["ownerid"] = ownerDiffers ? new EntityReference("systemuser", Guid.NewGuid()) : source["ownerid"];

        return RunWithRealComparerAsync(config, source, target);
    }

    private async Task<TableComparisonResult> RunWithRealComparerAsync(RefDataCompareConfig config, Entity source, Entity target)
    {
        SetupConfigFile("config.json", config);

        _mockSourceClient.Setup(c => c.RetrieveRecords("rob_setting", It.IsAny<string?>()))
            .Returns(new EntityCollection { Entities = { source } });
        _mockTargetClient.Setup(c => c.RetrieveRecords("rob_setting", It.IsAny<string?>()))
            .Returns(new EntityCollection { Entities = { target } });

        ComparisonResult? reported = null;
        _mockReporter.Setup(r => r.GenerateReportAsync(It.IsAny<ComparisonResult>(), It.IsAny<string>()))
            .Callback<ComparisonResult, string>((result, _) => reported = result)
            .Returns(Task.CompletedTask);

        var command = new RefDataCompareCommand(
            _mockLogger.Object,
            _mockSourceClient.Object,
            _mockTargetClient.Object,
            new RecordComparer(),
            _mockReporter.Object,
            _mockFileWriter.Object);

        var exitCode = await command.ExecuteAsync("config.json", "report.xlsx");

        Assert.Equal(0, exitCode);
        Assert.NotNull(reported);
        return Assert.Single(reported!.TableResults);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_IncludeFieldsWithoutSystemFields_NoSystemFieldDifferences()
    {
        // excludeSystemFields false stops the command hiding system fields, but an include
        // allowlist still restricts what is compared
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name" } }
            }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_IncludeFieldsNamesCreatedOn_OnlyCreatedOnReported()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "CreatedOn" } }
            }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        var difference = Assert.Single(tableResult.Differences);
        var fieldDifference = Assert.Single(difference.FieldDifferences);
        Assert.Equal("createdon", fieldDifference.FieldName);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_DefaultExcludeSystemFields_CreatedOnIncluded_ReportedOwnerStillHidden()
    {
        // Opting in is per field: naming createdon does not let ownerid through
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "createdon" } }
            }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        var difference = Assert.Single(tableResult.Differences);
        var fieldDifference = Assert.Single(difference.FieldDifferences);
        Assert.Equal("createdon", fieldDifference.FieldName);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_IncludedButTableExcluded_ExcludeWins()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig>
            {
                new()
                {
                    LogicalName = "rob_setting",
                    IncludeFields = new List<string> { "rob_name", "createdon", "ownerid" },
                    ExcludeFields = new List<string> { "OwnerId" }
                }
            }
        };

        var tableResult = await RunWithRealComparerCreatedOnAndOwnerDifferAsync(config);

        var difference = Assert.Single(tableResult.Differences);
        var fieldDifference = Assert.Single(difference.FieldDifferences);
        Assert.Equal("createdon", fieldDifference.FieldName);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_PrimaryIdFieldNotTableNameId_TableNameIdMatchingRecordId_NoSpuriousDifference()
    {
        // primaryIdField set to another column means the <tableName>id guess is not applied, so
        // rob_settingid is compared - it equals the record Id on both sides, so no difference
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting", PrimaryIdField = "rob_customkey" } }
        };

        var tableResult = await RunWithRealComparerAsync(config, "rob_customkey", Guid.NewGuid(), Guid.NewGuid());

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_ComparerMutatesExcludeSet_DoesNotLeakIntoNextTableOrSharedList()
    {
        // Each table gets its own exclude set, built from the shared immutable SystemFields list
        var config = new RefDataCompareConfig
        {
            GlobalExcludeFields = new List<string> { "rob_global" },
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_first" },
                new() { LogicalName = "rob_second" }
            }
        };
        SetupConfigFile("config.json", config);
        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>())).Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>())).Returns(new EntityCollection());

        var snapshots = new Dictionary<string, HashSet<string>>();
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Callback<string, EntityCollection, EntityCollection, HashSet<string>, ISet<string>?, string?, string?>(
                (table, _, _, exclude, _, _, _) =>
                {
                    snapshots[table] = new HashSet<string>(exclude, StringComparer.OrdinalIgnoreCase);
                    exclude.Clear();
                })
            .Returns(new TableComparisonResult());

        var exitCode = await _command.ExecuteAsync("config.json", "report.xlsx");

        Assert.Equal(0, exitCode);
        Assert.True(snapshots["rob_second"].IsSupersetOf(SystemFields.Default));
        Assert.Contains("rob_global", snapshots["rob_second"]);
        Assert.Equal(16, SystemFields.Default.Count);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_OrganizationIdInIncludeFields_DefaultExcludeSystemFields_Reported()
    {
        // Naming organizationid in includeFields opts it back in even with the default system-field list on
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "OrganizationId" } }
            }
        };

        var tableResult = await RunWithRealComparerAsync(
            config,
            "organizationid",
            new EntityReference("organization", Guid.NewGuid()),
            new EntityReference("organization", Guid.NewGuid()));

        var difference = Assert.Single(tableResult.Differences);
        var fieldDifference = Assert.Single(difference.FieldDifferences);
        Assert.Equal("organizationid", fieldDifference.FieldName);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_OrganizationIdIncludedButGloballyExcluded_NoDifference()
    {
        var config = new RefDataCompareConfig
        {
            GlobalExcludeFields = new List<string> { "ORGANIZATIONID" },
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "organizationid" } }
            }
        };

        var tableResult = await RunWithRealComparerAsync(
            config,
            "organizationid",
            new EntityReference("organization", Guid.NewGuid()),
            new EntityReference("organization", Guid.NewGuid()));

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_ExcludeSystemFieldsFalse_OrganizationIdInTableExcludeFields_NoDifference()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_setting", ExcludeFields = new List<string> { "organizationid" } }
            }
        };

        var tableResult = await RunWithRealComparerAsync(
            config,
            "organizationid",
            new EntityReference("organization", Guid.NewGuid()),
            new EntityReference("organization", Guid.NewGuid()));

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_RealComparer_OrganizationIdSameInBothEnvironments_ExcludeSystemFieldsFalse_NoDifference()
    {
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = false,
            Tables = new List<RefDataTableConfig> { new() { LogicalName = "rob_setting" } }
        };
        var orgId = Guid.NewGuid();

        var tableResult = await RunWithRealComparerAsync(
            config,
            "organizationid",
            new EntityReference("organization", orgId),
            new EntityReference("organization", orgId));

        Assert.False(tableResult.HasDifferences);
    }

    [Fact]
    public async Task ExecuteAsync_OrganizationIdIncludedOnOneTable_OtherTableStillExcludesIt()
    {
        var config = new RefDataCompareConfig
        {
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_first", IncludeFields = new List<string> { "rob_name", "organizationid" } },
                new() { LogicalName = "rob_second" }
            }
        };

        var excludeByTable = await RunAndCaptureExcludeFieldsByTableAsync(config);

        Assert.DoesNotContain("organizationid", excludeByTable["rob_first"]);
        Assert.Contains("ownerid", excludeByTable["rob_first"]);
        Assert.Contains("organizationid", excludeByTable["rob_second"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_ComparerAddsToExcludeSet_DoesNotLeakIntoNextTable(bool excludeSystemFields)
    {
        // BuildSystemFieldSet now hands back a shared immutable set (SystemFields.Default or
        // FrozenSet.Empty); each table must still get its own mutable copy
        var config = new RefDataCompareConfig
        {
            ExcludeSystemFields = excludeSystemFields,
            Tables = new List<RefDataTableConfig>
            {
                new() { LogicalName = "rob_first" },
                new() { LogicalName = "rob_second" },
                new() { LogicalName = "rob_third", IncludeFields = new List<string> { "ownerid" } }
            }
        };
        SetupConfigFile("config.json", config);
        _mockSourceClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>())).Returns(new EntityCollection());
        _mockTargetClient.Setup(c => c.RetrieveRecords(It.IsAny<string>(), It.IsAny<string?>())).Returns(new EntityCollection());

        var snapshots = new Dictionary<string, HashSet<string>>();
        _mockComparer.Setup(c => c.CompareRecords(
                It.IsAny<string>(), It.IsAny<EntityCollection>(), It.IsAny<EntityCollection>(),
                It.IsAny<HashSet<string>>(), It.IsAny<ISet<string>?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .Callback<string, EntityCollection, EntityCollection, HashSet<string>, ISet<string>?, string?, string?>(
                (table, _, _, exclude, _, _, _) =>
                {
                    snapshots[table] = new HashSet<string>(exclude, StringComparer.OrdinalIgnoreCase);
                    exclude.Add("rob_leaked");
                    exclude.Remove("organizationid");
                })
            .Returns(new TableComparisonResult());

        var exitCode = await _command.ExecuteAsync("config.json", "report.xlsx");

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("rob_leaked", snapshots["rob_second"]);
        Assert.DoesNotContain("rob_leaked", snapshots["rob_third"]);
        Assert.Equal(excludeSystemFields, snapshots["rob_second"].Contains("organizationid"));
        Assert.Equal(excludeSystemFields, snapshots["rob_third"].Contains("organizationid"));
        Assert.DoesNotContain("ownerid", snapshots["rob_third"]);
        Assert.Contains("organizationid", SystemFields.Default);
        Assert.Equal(16, SystemFields.Default.Count);
    }

    [Fact]
    public void CreateCliCommand_ReturnsValidCommand()
    {
        var command = RefDataCompareCommand.CreateCliCommand();

        Assert.NotNull(command);
        Assert.Equal("refdata-compare", command.Name);
    }
}
