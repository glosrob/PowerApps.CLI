using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Moq;
using PowerApps.CLI.Infrastructure;
using PowerApps.CLI.Models;
using PowerApps.CLI.Services;
using Xunit;

namespace PowerApps.CLI.Tests.Services;

public class RefDataMigratorTests
{
    private readonly Mock<IConsoleLogger> _mockLogger;
    private readonly Mock<IDataverseClient> _mockSourceClient;
    private readonly Mock<IDataverseClient> _mockTargetClient;
    private readonly RefDataMigrator _migrator;

    public RefDataMigratorTests()
    {
        _mockLogger = new Mock<IConsoleLogger>();
        _mockSourceClient = new Mock<IDataverseClient>();
        _mockTargetClient = new Mock<IDataverseClient>();

        _mockSourceClient.Setup(c => c.GetEnvironmentUrl()).Returns("https://source.crm.dynamics.com");
        _mockTargetClient.Setup(c => c.GetEnvironmentUrl()).Returns("https://target.crm.dynamics.com");

        _migrator = new RefDataMigrator(_mockLogger.Object, _mockSourceClient.Object, _mockTargetClient.Object);
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_WithNullLogger_ThrowsArgumentNullException()
    {
        var ex = Assert.Throws<ArgumentNullException>(() =>
            new RefDataMigrator(null!, _mockSourceClient.Object, _mockTargetClient.Object));
        Assert.Equal("logger", ex.ParamName);
    }

    [Fact]
    public void Constructor_WithNullSourceClient_ThrowsArgumentNullException()
    {
        var ex = Assert.Throws<ArgumentNullException>(() =>
            new RefDataMigrator(_mockLogger.Object, null!, _mockTargetClient.Object));
        Assert.Equal("sourceClient", ex.ParamName);
    }

    [Fact]
    public void Constructor_WithNullTargetClient_ThrowsArgumentNullException()
    {
        var ex = Assert.Throws<ArgumentNullException>(() =>
            new RefDataMigrator(_mockLogger.Object, _mockSourceClient.Object, null!));
        Assert.Equal("targetClient", ex.ParamName);
    }

    #endregion

    #region Pass 1 - Flat Data Upsert Tests

    [Fact]
    public async Task MigrateAsync_Pass1_UpsertsOnlyFlatDataStrippingLookups()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name", "industrycode", "parentaccountid");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test Account";
        record["industrycode"] = new OptionSetValue(1);
        record["parentaccountid"] = new EntityReference("account", Guid.NewGuid());
        SetupSourceRecords("account", record);

        var executeMultipleResponse = CreateSuccessResponse(1);
        SetupExecuteMultiple(executeMultipleResponse);

        // Capture the first ExecuteMultiple call
        OrganizationRequestCollection? capturedRequests = null;
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => capturedRequests ??= reqs)
            .Returns(executeMultipleResponse);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Pass 1 should contain flat data only (no EntityReference)
        Assert.NotNull(capturedRequests);
        Assert.Single(capturedRequests);
        var upsert = Assert.IsType<UpsertRequest>(capturedRequests[0]);
        Assert.True(upsert.Target.Contains("name"));
        Assert.True(upsert.Target.Contains("industrycode"));
        Assert.False(upsert.Target.Contains("parentaccountid"));
    }

    [Fact]
    public async Task MigrateAsync_Pass1_SetsUpsertedCountCorrectly()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record1 = new Entity("account", Guid.NewGuid());
        record1["name"] = "Account 1";
        var record2 = new Entity("account", Guid.NewGuid());
        record2["name"] = "Account 2";
        SetupSourceRecords("account", record1, record2);

        SetupExecuteMultiple(CreateSuccessResponse(2));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Equal(2, result.TableResults[0].UpsertedCount);
        Assert.Equal(2, result.TableResults[0].RecordCount);
    }

    #endregion

    #region Pass 2 - Lookup Patching Tests

    [Fact]
    public async Task MigrateAsync_Pass2_PatchesLookupsInSecondPass()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name", "parentaccountid");
        SetupMetadata("account", metadata);

        var parentRef = new EntityReference("account", Guid.NewGuid());
        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Child Account";
        record["parentaccountid"] = parentRef;
        SetupSourceRecords("account", record);

        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Two ExecuteMultiple calls: pass 1 (flat) and pass 2 (lookups)
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), true), Times.Exactly(2));
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_Pass2_SkippedWhenNoLookups()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Simple Account";
        SetupSourceRecords("account", record);

        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Only one ExecuteMultiple call (pass 1 only)
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), true), Times.Once);
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    #endregion

    #region Pass 3 - State Management Tests

    [Fact]
    public async Task MigrateAsync_Pass3_SetsStateWhenManageStateEnabled()
    {
        // Arrange
        var config = CreateConfig("account", manageState: true);
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Inactive Account";
        record["statecode"] = new OptionSetValue(1); // Inactive
        record["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("account", record);

        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Pass 1 (upsert) + Pass 3 (state) = 2 calls
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), true), Times.Exactly(2));
        Assert.Equal(1, result.TableResults[0].StateChangesCount);
    }

    [Fact]
    public async Task MigrateAsync_Pass3_SkippedWhenManageStateDisabled()
    {
        // Arrange
        var config = CreateConfig("account", manageState: false);
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Inactive Account";
        record["statecode"] = new OptionSetValue(1);
        record["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("account", record);

        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Only pass 1 (no state change)
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), true), Times.Once);
        Assert.Equal(0, result.TableResults[0].StateChangesCount);
    }

    [Fact]
    public async Task MigrateAsync_Pass3_UsesUpdateRequestWithStateAndStatusOnly()
    {
        // Arrange
        var config = CreateConfig("account", manageState: true);
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Inactive Account";
        record["statecode"] = new OptionSetValue(1);
        record["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("account", record);

        var captured = new List<OrganizationRequestCollection>();
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured.Add(reqs))
            .Returns(CreateSuccessResponse(1));

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - last batch is the state pass: an Update carrying only statecode + statuscode
        var update = Assert.IsType<UpdateRequest>(Assert.Single(captured.Last()));
        Assert.Equal(record.Id, update.Target.Id);
        Assert.Equal(2, update.Target.Attributes.Count);
        Assert.Equal(1, ((OptionSetValue)update.Target["statecode"]).Value);
        Assert.Equal(2, ((OptionSetValue)update.Target["statuscode"]).Value);
    }

    [Fact]
    public async Task MigrateAsync_Pass3_ForceMode_IncludesActiveRecords()
    {
        // Arrange - force pushes state for every record, so target-inactive records get reactivated
        var config = CreateConfig("account", manageState: true);
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Active Account";
        record["statecode"] = new OptionSetValue(0);
        record["statuscode"] = new OptionSetValue(1);
        SetupSourceRecords("account", record);

        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Pass 1 (upsert) + Pass 3 (state) = 2 calls
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), true), Times.Exactly(2));
        Assert.Equal(1, result.TableResults[0].StateChangesCount);
    }

    #endregion

    #region Dry Run Tests

    [Fact]
    public async Task MigrateAsync_DryRun_DoesNotCallExecuteMultiple()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name", "parentaccountid");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test";
        record["parentaccountid"] = new EntityReference("account", Guid.NewGuid());
        record["statecode"] = new OptionSetValue(1);
        record["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("account", record);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: true, force: true);

        // Assert
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
        Assert.True(result.IsDryRun);
    }

    #endregion

    #region Batch Size Tests

    [Fact]
    public async Task MigrateAsync_RespectsBatchSize()
    {
        // Arrange - 3 records with batch size of 2 = 2 batches
        var config = new RefDataMigrateConfig
        {
            BatchSize = 2,
            Tables = new List<MigrateTableConfig> { new() { LogicalName = "account" } }
        };
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var records = new List<Entity>();
        for (int i = 0; i < 3; i++)
        {
            var record = new Entity("account", Guid.NewGuid());
            record["name"] = $"Account {i}";
            records.Add(record);
        }
        SetupSourceRecords("account", records.ToArray());

        SetupExecuteMultiple(CreateSuccessResponse(2));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - 2 batches for pass 1
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), true), Times.Exactly(2));
    }

    #endregion

    #region Error Handling Tests

    [Fact]
    public async Task MigrateAsync_CapturesFaultedResponses()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Bad Account";
        SetupSourceRecords("account", record);

        var faultedResponse = CreateFaultedResponse(0, "Duplicate key error");
        SetupExecuteMultiple(faultedResponse);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Single(result.TableResults[0].Errors);
        Assert.Equal("Duplicate key error", result.TableResults[0].Errors[0].ErrorMessage);
        Assert.Equal(record.Id, result.TableResults[0].Errors[0].RecordId);
        Assert.True(result.HasErrors);
    }

    #endregion

    #region Column Filtering Tests

    [Fact]
    public async Task MigrateAsync_ExcludesSystemFields()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name", "createdby", "modifiedon");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test";
        record["createdby"] = new EntityReference("systemuser", Guid.NewGuid());
        record["modifiedon"] = DateTime.UtcNow;
        SetupSourceRecords("account", record);

        OrganizationRequestCollection? captured = null;
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured ??= reqs)
            .Returns(CreateSuccessResponse(1));

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Only name should be in the upsert, not system fields
        Assert.NotNull(captured);
        var upsert = Assert.IsType<UpsertRequest>(captured[0]);
        Assert.True(upsert.Target.Contains("name"));
        Assert.False(upsert.Target.Contains("createdby"));
        Assert.False(upsert.Target.Contains("modifiedon"));
    }

    [Fact]
    public async Task MigrateAsync_ExcludesUserSpecifiedColumns()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "account", ExcludeFields = new List<string> { "description" } }
            }
        };
        var metadata = CreateMetadata("account", "accountid", "name", "description");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test";
        record["description"] = "Should be excluded";
        SetupSourceRecords("account", record);

        OrganizationRequestCollection? captured = null;
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured ??= reqs)
            .Returns(CreateSuccessResponse(1));

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.NotNull(captured);
        var upsert = Assert.IsType<UpsertRequest>(captured[0]);
        Assert.True(upsert.Target.Contains("name"));
        Assert.False(upsert.Target.Contains("description"));
    }

    [Fact]
    public async Task MigrateAsync_ExcludesNonWritableColumns()
    {
        // Arrange
        var config = CreateConfig("account");

        // Create metadata where "computedfield" is not writable
        var metadata = CreateEntityMetadata("account", "accountid",
            CreateAttributeMetadata("name", true, true),
            CreateAttributeMetadata("computedfield", false, false));
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test";
        record["computedfield"] = "Computed";
        SetupSourceRecords("account", record);

        OrganizationRequestCollection? captured = null;
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured ??= reqs)
            .Returns(CreateSuccessResponse(1));

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.NotNull(captured);
        var upsert = Assert.IsType<UpsertRequest>(captured[0]);
        Assert.True(upsert.Target.Contains("name"));
        Assert.False(upsert.Target.Contains("computedfield"));
    }

    [Fact]
    public async Task MigrateAsync_IncludeFields_OnlySyncsSpecifiedFields()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "team", IncludeFields = new List<string> { "name", "description" } }
            }
        };
        var metadata = CreateMetadata("team", "teamid", "name", "description", "emailaddress", "organizationid");
        SetupMetadata("team", metadata);

        var record = new Entity("team", Guid.NewGuid());
        record["name"] = "Test Team";
        record["description"] = "A team";
        record["emailaddress"] = "team@test.com";
        record["organizationid"] = new EntityReference("organization", Guid.NewGuid());
        SetupSourceRecords("team", record);

        OrganizationRequestCollection? captured = null;
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured ??= reqs)
            .Returns(CreateSuccessResponse(1));

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - Only name and description should be included
        Assert.NotNull(captured);
        var upsert = Assert.IsType<UpsertRequest>(captured[0]);
        Assert.True(upsert.Target.Contains("name"));
        Assert.True(upsert.Target.Contains("description"));
        Assert.False(upsert.Target.Contains("emailaddress"));
        Assert.False(upsert.Target.Contains("organizationid"));
    }

    [Fact]
    public async Task MigrateAsync_IncludeFields_NonWritableSystemFieldStillExcluded()
    {
        // Arrange - createdby is named in includeFields but is not valid for create or update,
        // so it still drops out via the metadata check
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "account", IncludeFields = new List<string> { "name", "createdby", "owninguser" } }
            }
        };
        var metadata = CreateEntityMetadata("account", "accountid",
            CreateAttributeMetadata("name", true, true),
            CreateAttributeMetadata("createdby", false, false),
            CreateAttributeMetadata("owninguser", false, false));
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test";
        record["createdby"] = new EntityReference("systemuser", Guid.NewGuid());
        record["owninguser"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("account", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - only the flat pass runs; no request carries createdby or owninguser
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.True(upsert.Target.Contains("name"));
        Assert.False(upsert.Target.Contains("createdby"));
        Assert.False(upsert.Target.Contains("owninguser"));
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_IncludeFields_OrganizationIdIncludedButNotWritable_NotWritten()
    {
        // Arrange - organizationid is opted in via includeFields, but the real metadata marks it
        // as not valid for create or update, so the writable check drops it
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "organizationid" } }
            }
        };
        SetupMetadata("rob_setting", CreateEntityMetadata("rob_setting", "rob_settingid",
            CreateAttributeMetadata("rob_name", true, true),
            CreateAttributeMetadata("organizationid", false, false)));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["organizationid"] = new EntityReference("organization", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - only the flat pass runs, and nothing carries organizationid
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.True(upsert.Target.Contains("rob_name"));
        Assert.False(upsert.Target.Contains("organizationid"));
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_IncludeFields_OrganizationIdIncludedAndWritable_WrittenInLookupPass()
    {
        // Documents behaviour: if metadata ever reports organizationid as writable and the user
        // names it in includeFields, it is treated like any other opted-in lookup and written
        var orgRef = new EntityReference("organization", Guid.NewGuid());
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "OrganizationId" } }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "organizationid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["organizationid"] = orgRef;
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Equal(2, captured.Count);
        var flat = Assert.IsType<UpsertRequest>(Assert.Single(captured[0]));
        Assert.False(flat.Target.Contains("organizationid"));
        var lookup = Assert.IsType<UpsertRequest>(Assert.Single(captured[1]));
        Assert.Equal(orgRef, lookup.Target["organizationid"]);
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_OrganizationIdIncludedAndExcluded_ExcludeWins()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new()
                {
                    LogicalName = "rob_setting",
                    IncludeFields = new List<string> { "rob_name", "organizationid" },
                    ExcludeFields = new List<string> { "ORGANIZATIONID" }
                }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "organizationid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["organizationid"] = new EntityReference("organization", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.False(upsert.Target.Contains("organizationid"));
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_IncludeFields_OwnerIdIncluded_WrittenInLookupPass()
    {
        // Arrange
        var ownerRef = new EntityReference("team", Guid.NewGuid());
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "ownerid" } }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["ownerid"] = ownerRef;
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - flat pass has the name only; lookup pass sets ownerid
        Assert.Equal(2, captured.Count);
        var flat = Assert.IsType<UpsertRequest>(Assert.Single(captured[0]));
        Assert.True(flat.Target.Contains("rob_name"));
        Assert.False(flat.Target.Contains("ownerid"));
        var lookup = Assert.IsType<UpsertRequest>(Assert.Single(captured[1]));
        Assert.Equal(ownerRef, lookup.Target["ownerid"]);
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_IncludeFields_OwnerIdIncludedCaseInsensitive_Written()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "OwnerId" } }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Equal(2, captured.Count);
        var lookup = Assert.IsType<UpsertRequest>(Assert.Single(captured[1]));
        Assert.True(lookup.Target.Contains("ownerid"));
    }

    [Fact]
    public async Task MigrateAsync_OwnerIdNotIncluded_NotWritten()
    {
        // Arrange - no include list: ownerid stays a default system field and is skipped
        var config = CreateConfig("rob_setting");
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - only the flat pass runs, without ownerid
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.False(upsert.Target.Contains("ownerid"));
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    public static IEnumerable<object[]> DefaultSystemFieldNames()
    {
        return SystemFields.Default.Select(f => new object[] { f });
    }

    [Theory]
    [MemberData(nameof(DefaultSystemFieldNames))]
    public async Task MigrateAsync_EveryDefaultSystemField_NotWrittenWhenNotIncluded(string fieldName)
    {
        // Arrange - the metadata says the column is writable, so only the shared
        // system-field list keeps it out
        var config = CreateConfig("rob_setting");
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", fieldName));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record[fieldName] = "value";
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.True(upsert.Target.Contains("rob_name"));
        Assert.False(upsert.Target.Contains(fieldName));
    }

    [Fact]
    public async Task MigrateAsync_IncludeFieldsWithoutOwnerId_OwnerIdNotWritten()
    {
        // Arrange - an include list that doesn't name ownerid leaves it out
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name" } }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.False(upsert.Target.Contains("ownerid"));
    }

    [Fact]
    public async Task MigrateAsync_OwnerIdIncludedAndExcluded_ExcludeWins()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new()
                {
                    LogicalName = "rob_setting",
                    IncludeFields = new List<string> { "rob_name", "ownerid" },
                    ExcludeFields = new List<string> { "ownerid" }
                }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.False(upsert.Target.Contains("ownerid"));
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_OwnerIdIncludedAndChanged_PatchesOwner()
    {
        // Arrange - record exists in target with the same name but a different owner
        var recordId = Guid.NewGuid();
        var sourceOwner = new EntityReference("team", Guid.NewGuid());
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "ownerid" } }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var source = new Entity("rob_setting", recordId);
        source["rob_name"] = "Setting";
        source["ownerid"] = sourceOwner;
        SetupSourceRecords("rob_setting", source);

        var target = new Entity("rob_setting", recordId);
        target["rob_name"] = "Setting";
        target["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupTargetRecords("rob_setting", target);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert - no flat changes, only the owner is patched
        var lookup = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.Equal(sourceOwner, lookup.Target["ownerid"]);
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_OwnerIdIncludedAndSame_Skipped()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var owner = new EntityReference("team", Guid.NewGuid());
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_name", "ownerid" } }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var source = new Entity("rob_setting", recordId);
        source["rob_name"] = "Setting";
        source["ownerid"] = owner;
        SetupSourceRecords("rob_setting", source);

        var target = new Entity("rob_setting", recordId);
        target["rob_name"] = "Setting";
        target["ownerid"] = new EntityReference("team", owner.Id);
        SetupTargetRecords("rob_setting", target);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Empty(captured);
        Assert.Equal(1, result.TableResults[0].SkippedCount);
    }

    [Fact]
    public async Task MigrateAsync_EmptyIncludeFields_SyncsAllWritableFields()
    {
        // Arrange - empty includeColumns means sync everything (existing behaviour)
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "account", IncludeFields = new List<string>() }
            }
        };
        var metadata = CreateMetadata("account", "accountid", "name", "description");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test";
        record["description"] = "A description";
        SetupSourceRecords("account", record);

        OrganizationRequestCollection? captured = null;
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured ??= reqs)
            .Returns(CreateSuccessResponse(1));

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - both fields should be included
        Assert.NotNull(captured);
        var upsert = Assert.IsType<UpsertRequest>(captured[0]);
        Assert.True(upsert.Target.Contains("name"));
        Assert.True(upsert.Target.Contains("description"));
    }

    #endregion

    #region Empty Table Tests

    [Fact]
    public async Task MigrateAsync_EmptyTable_ReturnsZeroCounts()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);
        SetupSourceRecords("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Equal(0, result.TableResults[0].RecordCount);
        Assert.Equal(0, result.TableResults[0].UpsertedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    #endregion

    #region Summary Tests

    [Fact]
    public async Task MigrateAsync_PopulatesSummaryCorrectly()
    {
        // Arrange
        var config = CreateConfig("account");
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var record = new Entity("account", Guid.NewGuid());
        record["name"] = "Test";
        SetupSourceRecords("account", record);
        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Equal("https://source.crm.dynamics.com", result.SourceEnvironment);
        Assert.Equal("https://target.crm.dynamics.com", result.TargetEnvironment);
        Assert.False(result.IsDryRun);
        Assert.Single(result.TableResults);
        Assert.True(result.Duration.TotalMilliseconds >= 0);
    }

    #endregion

    #region N:N Relationship Tests

    [Fact]
    public async Task MigrateAsync_Pass4_AssociatesMissingRelationships()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new() { RelationshipName = "entity1_entity2" }
            }
        };

        var relMetadata = CreateManyToManyMetadata("entity1_entity2", "entity1_entity2", "entity1", "entity1id", "entity2", "entity2id");
        _mockSourceClient.Setup(c => c.GetManyToManyRelationshipMetadata("entity1_entity2")).Returns(relMetadata);

        // Source has 2 associations
        var pair1Id1 = Guid.NewGuid();
        var pair1Id2 = Guid.NewGuid();
        var pair2Id1 = Guid.NewGuid();
        var pair2Id2 = Guid.NewGuid();

        var sourceRecord1 = new Entity("entity1_entity2");
        sourceRecord1["entity1id"] = pair1Id1;
        sourceRecord1["entity2id"] = pair1Id2;
        var sourceRecord2 = new Entity("entity1_entity2");
        sourceRecord2["entity1id"] = pair2Id1;
        sourceRecord2["entity2id"] = pair2Id2;

        _mockSourceClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection(new List<Entity> { sourceRecord1, sourceRecord2 }));

        // Target has 0 existing
        _mockTargetClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection());

        SetupExecuteMultiple(CreateSuccessResponse(2));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Single(result.ManyToManyResults);
        Assert.Equal(2, result.ManyToManyResults[0].SourceCount);
        Assert.Equal(0, result.ManyToManyResults[0].TargetExistingCount);
        Assert.Equal(2, result.ManyToManyResults[0].AssociatedCount);
        Assert.Equal(0, result.ManyToManyResults[0].DisassociatedCount);
    }

    [Fact]
    public async Task MigrateAsync_Pass4_DisassociatesRemovedRelationships()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new() { RelationshipName = "entity1_entity2" }
            }
        };

        var relMetadata = CreateManyToManyMetadata("entity1_entity2", "entity1_entity2", "entity1", "entity1id", "entity2", "entity2id");
        _mockSourceClient.Setup(c => c.GetManyToManyRelationshipMetadata("entity1_entity2")).Returns(relMetadata);

        // Source has 0 associations
        _mockSourceClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection());

        // Target has 1 existing that should be removed
        var targetRecord = new Entity("entity1_entity2");
        targetRecord["entity1id"] = Guid.NewGuid();
        targetRecord["entity2id"] = Guid.NewGuid();

        _mockTargetClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection(new List<Entity> { targetRecord }));

        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Single(result.ManyToManyResults);
        Assert.Equal(0, result.ManyToManyResults[0].AssociatedCount);
        Assert.Equal(1, result.ManyToManyResults[0].DisassociatedCount);
    }

    [Fact]
    public async Task MigrateAsync_Pass4_SkipsExistingAssociations()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new() { RelationshipName = "entity1_entity2" }
            }
        };

        var relMetadata = CreateManyToManyMetadata("entity1_entity2", "entity1_entity2", "entity1", "entity1id", "entity2", "entity2id");
        _mockSourceClient.Setup(c => c.GetManyToManyRelationshipMetadata("entity1_entity2")).Returns(relMetadata);

        // Same association exists in both source and target
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();

        var record = new Entity("entity1_entity2");
        record["entity1id"] = id1;
        record["entity2id"] = id2;

        _mockSourceClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection(new List<Entity> { record }));
        _mockTargetClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection(new List<Entity> { record }));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert - no ExecuteMultiple calls for associations (already in sync)
        Assert.Equal(0, result.ManyToManyResults[0].AssociatedCount);
        Assert.Equal(0, result.ManyToManyResults[0].DisassociatedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_Pass4_DryRunDoesNotExecute()
    {
        // Arrange
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new() { RelationshipName = "entity1_entity2" }
            }
        };

        var relMetadata = CreateManyToManyMetadata("entity1_entity2", "entity1_entity2", "entity1", "entity1id", "entity2", "entity2id");
        _mockSourceClient.Setup(c => c.GetManyToManyRelationshipMetadata("entity1_entity2")).Returns(relMetadata);

        var sourceRecord = new Entity("entity1_entity2");
        sourceRecord["entity1id"] = Guid.NewGuid();
        sourceRecord["entity2id"] = Guid.NewGuid();

        _mockSourceClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection(new List<Entity> { sourceRecord }));
        _mockTargetClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection());

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: true, force: true);

        // Assert
        Assert.Equal(1, result.ManyToManyResults[0].AssociatedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_Pass4_WithExplicitFields_SkipsMetadataLookup()
    {
        // Arrange — supply all explicit entity fields so no metadata API call is needed
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>(),
            Relationships = new List<RefDataRelationshipConfig>
            {
                new()
                {
                    RelationshipName = "entity1_entity2",
                    IntersectEntity = "entity1_entity2",
                    Entity1 = "entity1",
                    Entity1IdField = "entity1id",
                    Entity2 = "entity2",
                    Entity2IdField = "entity2id"
                }
            }
        };

        // Source has 1 association, target has 0
        var sourceRecord = new Entity("entity1_entity2");
        sourceRecord["entity1id"] = Guid.NewGuid();
        sourceRecord["entity2id"] = Guid.NewGuid();

        _mockSourceClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection(new List<Entity> { sourceRecord }));
        _mockTargetClient.Setup(c => c.RetrieveRecordsByFetchXml(It.IsAny<string>()))
            .Returns(new EntityCollection());

        SetupExecuteMultiple(CreateSuccessResponse(1));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert — metadata lookup was NOT called
        _mockSourceClient.Verify(c => c.GetManyToManyRelationshipMetadata(It.IsAny<string>()), Times.Never);
        Assert.Single(result.ManyToManyResults);
        Assert.Equal(1, result.ManyToManyResults[0].AssociatedCount);
    }

    #endregion

    #region Diff-Based Sync Tests

    [Fact]
    public async Task MigrateAsync_DiffMode_SkipsUnchangedRecords()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(1, result.TableResults[0].RecordCount);
        Assert.Equal(1, result.TableResults[0].SkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Theory]
    [InlineData(new[] { 1, 2 }, new[] { 1, 2 })]
    [InlineData(new[] { 1, 2 }, new[] { 2, 1 })]
    public async Task MigrateAsync_DiffMode_SkipsUnchangedMultiSelectChoices(int[] sourceOptions, int[] targetOptions)
    {
        // Before #133 two OptionSetValueCollection instances were compared by reference, so an
        // unchanged multi-select column always counted as a change.
        var recordId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_regions"));

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Setting";
        sourceRecord["rob_regions"] = CreateOptions(sourceOptions);
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Setting";
        targetRecord["rob_regions"] = CreateOptions(targetOptions);
        SetupTargetRecords("rob_setting", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));

        var result = await _migrator.MigrateAsync(CreateConfig("rob_setting"), dryRun: false, force: false);

        Assert.Equal(1, result.TableResults[0].SkippedCount);
        Assert.Equal(0, result.TableResults[0].UpsertedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_DetectsChangedMultiSelectChoices()
    {
        var recordId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_regions"));

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Setting";
        sourceRecord["rob_regions"] = CreateOptions(1, 2);
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Setting";
        targetRecord["rob_regions"] = CreateOptions(1);
        SetupTargetRecords("rob_setting", targetRecord);

        var captured = CaptureExecuteMultiple();

        var result = await _migrator.MigrateAsync(CreateConfig("rob_setting"), dryRun: false, force: false);

        Assert.Equal(0, result.TableResults[0].SkippedCount);
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(captured.SelectMany(r => r)));
        var sent = Assert.IsType<OptionSetValueCollection>(upsert.Target["rob_regions"]);
        Assert.Equal(new[] { 1, 2 }, sent.Select(o => o.Value).ToArray());
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_SkipsUnchangedImageColumn()
    {
        // byte[] used to be compared by reference, so an unchanged image always counted as a change.
        var recordId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_image"));

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Setting";
        sourceRecord["rob_image"] = new byte[] { 1, 2, 3 };
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Setting";
        targetRecord["rob_image"] = new byte[] { 1, 2, 3 };
        SetupTargetRecords("rob_setting", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));

        var result = await _migrator.MigrateAsync(CreateConfig("rob_setting"), dryRun: false, force: false);

        Assert.Equal(1, result.TableResults[0].SkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_DetectsChangedImageColumn()
    {
        var recordId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_image"));

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Setting";
        sourceRecord["rob_image"] = new byte[] { 1, 2, 3 };
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Setting";
        targetRecord["rob_image"] = new byte[] { 1, 2, 4 };
        SetupTargetRecords("rob_setting", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(1));

        var result = await _migrator.MigrateAsync(CreateConfig("rob_setting"), dryRun: false, force: false);

        Assert.Equal(0, result.TableResults[0].SkippedCount);
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
    }

    private static OptionSetValueCollection CreateOptions(params int[] values)
    {
        var options = new OptionSetValueCollection();
        foreach (var value in values)
        {
            options.Add(new OptionSetValue(value));
        }

        return options;
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_IncludesNewRecords()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "New Record";
        SetupSourceRecords("account", sourceRecord);

        // Target has no records
        SetupTargetRecords("account");

        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(0, result.TableResults[0].SkippedCount);
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_DetectsChangedFlatValues()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Updated Name";
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Old Name";
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(0, result.TableResults[0].SkippedCount);
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_DetectsChangedLookupValues()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name", "parentid");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        sourceRecord["parentid"] = new EntityReference("account", Guid.NewGuid());
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["parentid"] = new EntityReference("account", Guid.NewGuid());
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert - flat unchanged so skipped from flat, but lookups changed so patched
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_DetectsChangedState()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        sourceRecord["statecode"] = new OptionSetValue(1);
        sourceRecord["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["statecode"] = new OptionSetValue(0);
        targetRecord["statuscode"] = new OptionSetValue(1);
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateConfig("account", manageState: true);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(1, result.TableResults[0].StateChangesCount);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_SkipsMatchingState()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        sourceRecord["statecode"] = new OptionSetValue(1);
        sourceRecord["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["statecode"] = new OptionSetValue(1);
        targetRecord["statuscode"] = new OptionSetValue(2);
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));
        var config = CreateConfig("account", manageState: true);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert - state matches, so no SetState needed
        Assert.Equal(0, result.TableResults[0].StateChangesCount);
    }

    [Theory]
    [InlineData(0, 1, 1, 2, 1)] // reactivate: active in source, inactive in target
    [InlineData(1, 2, 1, 100000000, 1)] // status reason change within inactive state
    [InlineData(0, 1, 0, 100000001, 1)] // status reason change within active state
    [InlineData(1, 2, 1, 2, 0)] // matching state and status
    [InlineData(0, 1, 0, 1, 0)] // matching active
    public async Task MigrateAsync_DiffMode_StateChangeDetection(
        int sourceState, int sourceStatus, int targetState, int targetStatus, int expectedStateChanges)
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        sourceRecord["statecode"] = new OptionSetValue(sourceState);
        sourceRecord["statuscode"] = new OptionSetValue(sourceStatus);
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["statecode"] = new OptionSetValue(targetState);
        targetRecord["statuscode"] = new OptionSetValue(targetStatus);
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateConfig("account", manageState: true);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(expectedStateChanges, result.TableResults[0].StateChangesCount);
    }

    [Theory]
    [InlineData(0, 1, 0)] // new active record - created active, no state change needed
    [InlineData(1, 2, 1)] // new inactive record - needs deactivating after create
    public async Task MigrateAsync_DiffMode_NewRecord_StateChangeOnlyWhenInactive(
        int sourceState, int sourceStatus, int expectedStateChanges)
    {
        // Arrange
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", Guid.NewGuid());
        sourceRecord["name"] = "New";
        sourceRecord["statecode"] = new OptionSetValue(sourceState);
        sourceRecord["statuscode"] = new OptionSetValue(sourceStatus);
        SetupSourceRecords("account", sourceRecord);
        SetupTargetRecords("account");

        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateConfig("account", manageState: true);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(expectedStateChanges, result.TableResults[0].StateChangesCount);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_ClearsLookupNullInSource()
    {
        // Arrange — Dataverse omits null columns, so the cleared lookup is absent from the source record
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name", "parentaccountid");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["parentaccountid"] = new EntityReference("account", Guid.NewGuid());
        SetupTargetRecords("account", targetRecord);

        var captured = new List<OrganizationRequestCollection>();
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured.Add(reqs))
            .Returns(CreateSuccessResponse(1));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert — only the lookup patch runs (flat data unchanged), and it explicitly nulls the column
        Assert.Equal(0, result.TableResults[0].SkippedCount);
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
        var batch = Assert.Single(captured);
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(batch));
        Assert.True(upsert.Target.Contains("parentaccountid"));
        Assert.Null(upsert.Target["parentaccountid"]);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_ClearsFlatValueNullInSource()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name", "description");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["description"] = "Stale value";
        SetupTargetRecords("account", targetRecord);

        var captured = new List<OrganizationRequestCollection>();
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured.Add(reqs))
            .Returns(CreateSuccessResponse(1));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(0, result.TableResults[0].SkippedCount);
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
        var batch = Assert.Single(captured);
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(batch));
        Assert.True(upsert.Target.Contains("description"));
        Assert.Null(upsert.Target["description"]);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_IgnoresTargetOnlyValueOnExcludedOrNonWritableColumn()
    {
        // Arrange — description is excluded and createdon is a system field; neither should be cleared
        var recordId = Guid.NewGuid();
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "account", ExcludeFields = new List<string> { "description" } }
            }
        };
        var metadata = CreateMetadata("account", "accountid", "name", "description", "createdon");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["description"] = "Target only";
        targetRecord["createdon"] = DateTime.UtcNow;
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(1, result.TableResults[0].SkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_NullOnBothSides_SkipsRecord()
    {
        // Arrange — column absent from source and explicitly null in target is not a change
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name", "parentaccountid");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        SetupSourceRecords("account", sourceRecord);

        var targetRecord = new Entity("account", recordId);
        targetRecord["name"] = "Test";
        targetRecord["parentaccountid"] = null;
        SetupTargetRecords("account", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(1, result.TableResults[0].SkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_ForceMode_IncludesAllRecordsEvenIfUnchanged()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("account", "accountid", "name");
        SetupMetadata("account", metadata);

        var sourceRecord = new Entity("account", recordId);
        sourceRecord["name"] = "Test";
        SetupSourceRecords("account", sourceRecord);

        // No target records set up (force mode doesn't retrieve them)
        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateConfig("account");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Equal(0, result.TableResults[0].SkippedCount);
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
        _mockTargetClient.Verify(c => c.RetrieveRecords("account", It.IsAny<string?>()), Times.Never);
    }

    #endregion

    #region Create-Only Tests

    [Fact]
    public async Task MigrateAsync_CreateOnly_CreatesNewRecordsAndSkipsExisting()
    {
        // Arrange
        var existingId = Guid.NewGuid();
        var newId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_value");
        SetupMetadata("rob_setting", metadata);

        var sourceExisting = new Entity("rob_setting", existingId);
        sourceExisting["rob_name"] = "ApiUrl";
        sourceExisting["rob_value"] = "https://dev.example.com";
        var sourceNew = new Entity("rob_setting", newId);
        sourceNew["rob_name"] = "Timeout";
        sourceNew["rob_value"] = "30";
        SetupSourceRecords("rob_setting", sourceExisting, sourceNew);

        // Target already has ApiUrl with an environment-specific value
        var targetExisting = new Entity("rob_setting", existingId);
        targetExisting["rob_name"] = "ApiUrl";
        targetExisting["rob_value"] = "https://prod.example.com";
        SetupTargetRecords("rob_setting", targetExisting);

        var captured = CaptureExecuteMultiple();
        var config = CreateCreateOnlyConfig("rob_setting");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert — only the new record is sent, as a Create rather than an Upsert
        var batch = Assert.Single(captured);
        var create = Assert.IsType<CreateRequest>(Assert.Single(batch));
        Assert.Equal(newId, create.Target.Id);
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
        Assert.Equal(1, result.TableResults[0].ExistingSkippedCount);
        Assert.Equal(0, result.TableResults[0].SkippedCount);
        Assert.Equal(1, result.TotalExistingSkipped);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_DoesNotPatchLookupsOnExistingRecords()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_parentid");
        SetupMetadata("rob_setting", metadata);

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Setting";
        sourceRecord["rob_parentid"] = new EntityReference("rob_setting", Guid.NewGuid());
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Setting";
        targetRecord["rob_parentid"] = new EntityReference("rob_setting", Guid.NewGuid());
        SetupTargetRecords("rob_setting", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));
        var config = CreateCreateOnlyConfig("rob_setting");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
        Assert.Equal(1, result.TableResults[0].ExistingSkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_PatchesLookupsOnNewRecords()
    {
        // Arrange
        var newId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_parentid");
        SetupMetadata("rob_setting", metadata);

        var sourceRecord = new Entity("rob_setting", newId);
        sourceRecord["rob_name"] = "Child";
        sourceRecord["rob_parentid"] = new EntityReference("rob_setting", Guid.NewGuid());
        SetupSourceRecords("rob_setting", sourceRecord);
        SetupTargetRecords("rob_setting");

        var captured = CaptureExecuteMultiple();
        var config = CreateCreateOnlyConfig("rob_setting");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert — pass 1 creates without the lookup, pass 2 patches it onto the new record
        Assert.Equal(2, captured.Count);
        var create = Assert.IsType<CreateRequest>(Assert.Single(captured[0]));
        Assert.False(create.Target.Contains("rob_parentid"));
        var patch = Assert.IsType<UpsertRequest>(Assert.Single(captured[1]));
        Assert.Equal(newId, patch.Target.Id);
        Assert.True(patch.Target.Contains("rob_parentid"));
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_DoesNotClearValuesOnExistingRecords()
    {
        // Arrange — source has rob_value cleared (absent), target holds a value
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name", "rob_value");
        SetupMetadata("rob_setting", metadata);

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Setting";
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Setting";
        targetRecord["rob_value"] = "keep-me";
        SetupTargetRecords("rob_setting", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));
        var config = CreateCreateOnlyConfig("rob_setting");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(0, result.TableResults[0].UpsertedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_DoesNotChangeStateOfExistingRecords()
    {
        // Arrange — source inactive, target active
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name");
        SetupMetadata("rob_setting", metadata);

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Setting";
        sourceRecord["statecode"] = new OptionSetValue(1);
        sourceRecord["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Setting";
        targetRecord["statecode"] = new OptionSetValue(0);
        targetRecord["statuscode"] = new OptionSetValue(1);
        SetupTargetRecords("rob_setting", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));
        var config = CreateCreateOnlyConfig("rob_setting", manageState: true);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(0, result.TableResults[0].StateChangesCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_SetsStateOnNewInactiveRecords()
    {
        // Arrange
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name");
        SetupMetadata("rob_setting", metadata);

        var sourceRecord = new Entity("rob_setting", Guid.NewGuid());
        sourceRecord["rob_name"] = "Setting";
        sourceRecord["statecode"] = new OptionSetValue(1);
        sourceRecord["statuscode"] = new OptionSetValue(2);
        SetupSourceRecords("rob_setting", sourceRecord);
        SetupTargetRecords("rob_setting");

        SetupExecuteMultiple(CreateSuccessResponse(1));
        var config = CreateCreateOnlyConfig("rob_setting", manageState: true);

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
        Assert.Equal(1, result.TableResults[0].StateChangesCount);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_ForceMode_StillChecksTargetAndSkipsExisting()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name");
        SetupMetadata("rob_setting", metadata);

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Source value";
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Target value";
        SetupTargetRecords("rob_setting", targetRecord);

        SetupExecuteMultiple(CreateSuccessResponse(0));
        var config = CreateCreateOnlyConfig("rob_setting");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        _mockTargetClient.Verify(c => c.RetrieveRecords("rob_setting", It.IsAny<string?>()), Times.Once);
        Assert.Equal(1, result.TableResults[0].ExistingSkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_ForceMode_DoesNotAffectOtherTables()
    {
        // Arrange — one create-only table and one normal table in the same run
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name"));
        SetupMetadata("rob_country", CreateMetadata("rob_country", "rob_countryid", "rob_name"));

        var setting = new Entity("rob_setting", Guid.NewGuid());
        setting["rob_name"] = "Setting";
        SetupSourceRecords("rob_setting", setting);
        SetupTargetRecords("rob_setting");

        var country = new Entity("rob_country", Guid.NewGuid());
        country["rob_name"] = "UK";
        SetupSourceRecords("rob_country", country);

        var captured = CaptureExecuteMultiple();
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", CreateOnly = true },
                new() { LogicalName = "rob_country" }
            }
        };

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert — force still skips the target read for the normal table, which keeps upserting
        _mockTargetClient.Verify(c => c.RetrieveRecords("rob_country", It.IsAny<string?>()), Times.Never);
        Assert.Equal(2, captured.Count);
        Assert.IsType<CreateRequest>(Assert.Single(captured[0]));
        Assert.IsType<UpsertRequest>(Assert.Single(captured[1]));
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_DryRun_ReportsCountsWithoutExecuting()
    {
        // Arrange
        var existingId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name");
        SetupMetadata("rob_setting", metadata);

        var sourceExisting = new Entity("rob_setting", existingId);
        sourceExisting["rob_name"] = "Existing";
        var sourceNew = new Entity("rob_setting", Guid.NewGuid());
        sourceNew["rob_name"] = "New";
        SetupSourceRecords("rob_setting", sourceExisting, sourceNew);

        var targetExisting = new Entity("rob_setting", existingId);
        targetExisting["rob_name"] = "Existing";
        SetupTargetRecords("rob_setting", targetExisting);

        var config = CreateCreateOnlyConfig("rob_setting");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: true, force: false);

        // Assert
        Assert.Equal(1, result.TableResults[0].UpsertedCount);
        Assert.Equal(1, result.TableResults[0].ExistingSkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_WithoutCreateOnly_UpdatesExistingRecords()
    {
        // Arrange — regression: default tables still overwrite existing target records
        var recordId = Guid.NewGuid();
        var metadata = CreateMetadata("rob_setting", "rob_settingid", "rob_name");
        SetupMetadata("rob_setting", metadata);

        var sourceRecord = new Entity("rob_setting", recordId);
        sourceRecord["rob_name"] = "Source value";
        SetupSourceRecords("rob_setting", sourceRecord);

        var targetRecord = new Entity("rob_setting", recordId);
        targetRecord["rob_name"] = "Target value";
        SetupTargetRecords("rob_setting", targetRecord);

        var captured = CaptureExecuteMultiple();
        var config = CreateConfig("rob_setting");

        // Act
        var result = await _migrator.MigrateAsync(config, dryRun: false, force: false);

        // Assert
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.Equal(recordId, upsert.Target.Id);
        Assert.Equal(0, result.TableResults[0].ExistingSkippedCount);
    }

    #endregion

    #region Included System Field (ownerid) Edge Cases

    private static RefDataMigrateConfig CreateOwnerIncludedConfig(bool createOnly = false, params string[] excludeFields)
    {
        return new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new()
                {
                    LogicalName = "rob_setting",
                    CreateOnly = createOnly,
                    IncludeFields = new List<string> { "rob_name", "ownerid" },
                    ExcludeFields = excludeFields.ToList()
                }
            }
        };
    }

    [Fact]
    public async Task MigrateAsync_CreateOnly_OwnerIdIncluded_NewRecordGetsOwner_ExistingRecordUntouched()
    {
        // Arrange - one new record, one existing record whose owner differs in target
        var newId = Guid.NewGuid();
        var existingId = Guid.NewGuid();
        var newOwner = new EntityReference("team", Guid.NewGuid());
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var sourceNew = new Entity("rob_setting", newId);
        sourceNew["rob_name"] = "New";
        sourceNew["ownerid"] = newOwner;
        var sourceExisting = new Entity("rob_setting", existingId);
        sourceExisting["rob_name"] = "Existing";
        sourceExisting["ownerid"] = new EntityReference("team", Guid.NewGuid());
        SetupSourceRecords("rob_setting", sourceNew, sourceExisting);

        var targetExisting = new Entity("rob_setting", existingId);
        targetExisting["rob_name"] = "Existing";
        targetExisting["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupTargetRecords("rob_setting", targetExisting);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(CreateOwnerIncludedConfig(createOnly: true), dryRun: false, force: false);

        // Assert - Create for the new record without ownerid, then the owner set in the lookup pass;
        // the existing record is never reassigned
        Assert.Equal(2, captured.Count);
        var create = Assert.IsType<CreateRequest>(Assert.Single(captured[0]));
        Assert.Equal(newId, create.Target.Id);
        Assert.False(create.Target.Contains("ownerid"));
        var patch = Assert.IsType<UpsertRequest>(Assert.Single(captured[1]));
        Assert.Equal(newId, patch.Target.Id);
        Assert.Equal(newOwner, patch.Target["ownerid"]);
        Assert.Equal(1, result.TableResults[0].ExistingSkippedCount);
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_CreateOnlyWithForce_OwnerIdIncluded_ExistingRecordStillNotReassigned()
    {
        // Arrange - --force must not let a create-only table reassign an existing record's owner
        var recordId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var source = new Entity("rob_setting", recordId);
        source["rob_name"] = "Setting";
        source["ownerid"] = new EntityReference("team", Guid.NewGuid());
        SetupSourceRecords("rob_setting", source);

        var target = new Entity("rob_setting", recordId);
        target["rob_name"] = "Setting";
        target["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupTargetRecords("rob_setting", target);

        SetupExecuteMultiple(CreateSuccessResponse(0));

        // Act
        var result = await _migrator.MigrateAsync(CreateOwnerIncludedConfig(createOnly: true), dryRun: false, force: true);

        // Assert
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_DryRun_OwnerIdIncludedAndChanged_ReportsPatchButWritesNothing()
    {
        // Arrange
        var recordId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var source = new Entity("rob_setting", recordId);
        source["rob_name"] = "Setting";
        source["ownerid"] = new EntityReference("team", Guid.NewGuid());
        SetupSourceRecords("rob_setting", source);

        var target = new Entity("rob_setting", recordId);
        target["rob_name"] = "Setting";
        target["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupTargetRecords("rob_setting", target);

        // Act
        var result = await _migrator.MigrateAsync(CreateOwnerIncludedConfig(), dryRun: true, force: false);

        // Assert - the owner change is counted, but nothing reaches the target
        Assert.True(result.IsDryRun);
        Assert.Equal(1, result.TableResults[0].LookupsPatchedCount);
        Assert.Equal(0, result.TableResults[0].UpsertedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_OwnerIdIncluded_ExcludeInDifferentCase_ExcludeStillWins()
    {
        // Arrange - include "ownerid", exclude "OWNERID"
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(CreateOwnerIncludedConfig(false, "OWNERID"), dryRun: false, force: true);

        // Assert
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.False(upsert.Target.Contains("ownerid"));
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    [Fact]
    public async Task MigrateAsync_IncludeFieldsNamesPrimaryKey_PrimaryKeyNotWrittenAsColumn()
    {
        // Arrange - the primary key is named in includeFields alongside ownerid; it must still be
        // carried only as the record Id, never as a column value
        var recordId = Guid.NewGuid();
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = "rob_setting", IncludeFields = new List<string> { "rob_settingid", "rob_name", "ownerid" } }
            }
        };
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", recordId);
        record["rob_settingid"] = recordId;
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        await _migrator.MigrateAsync(config, dryRun: false, force: true);

        // Assert
        Assert.Equal(2, captured.Count);
        var flat = Assert.IsType<UpsertRequest>(Assert.Single(captured[0]));
        Assert.Equal(recordId, flat.Target.Id);
        Assert.False(flat.Target.Contains("rob_settingid"));
        var lookup = Assert.IsType<UpsertRequest>(Assert.Single(captured[1]));
        Assert.False(lookup.Target.Contains("rob_settingid"));
        Assert.True(lookup.Target.Contains("ownerid"));
    }

    [Fact]
    public async Task MigrateAsync_OwnerIdIncluded_OwnerMissingInTarget_ErrorRecordedInLookupPass()
    {
        // Arrange - plan item 3: no owner validation, Dataverse's fault is reported per record
        var recordId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var record = new Entity("rob_setting", recordId);
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        _mockTargetClient.SetupSequence(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Returns(CreateSuccessResponse(1))
            .Returns(CreateFaultedResponse(0, "systemuser With Id = ... Does Not Exist"));

        // Act
        var result = await _migrator.MigrateAsync(CreateOwnerIncludedConfig(), dryRun: false, force: true);

        // Assert - flat write succeeded, owner patch failed and is reported against the record
        var table = result.TableResults[0];
        Assert.Equal(1, table.UpsertedCount);
        Assert.Equal(0, table.LookupsPatchedCount);
        var error = Assert.Single(table.Errors);
        Assert.Equal(recordId, error.RecordId);
        Assert.Equal("Patch (lookups)", error.Phase);
        Assert.Contains("Does Not Exist", error.ErrorMessage);
    }

    [Fact]
    public async Task MigrateAsync_DiffMode_OwnerIdIncluded_SameOwnerIdDifferentOwnerType_Skipped()
    {
        // Lookups compare by record ID only (AttributeValues.AreEqual ignores the table), so the
        // same GUID as systemuser vs team counts as unchanged. GUIDs are unique across tables in
        // practice; this documents the behaviour rather than endorsing it.
        var recordId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name", "ownerid"));

        var source = new Entity("rob_setting", recordId);
        source["rob_name"] = "Setting";
        source["ownerid"] = new EntityReference("team", ownerId);
        SetupSourceRecords("rob_setting", source);

        var target = new Entity("rob_setting", recordId);
        target["rob_name"] = "Setting";
        target["ownerid"] = new EntityReference("systemuser", ownerId);
        SetupTargetRecords("rob_setting", target);

        SetupExecuteMultiple(CreateSuccessResponse(0));

        // Act
        var result = await _migrator.MigrateAsync(CreateOwnerIncludedConfig(), dryRun: false, force: false);

        // Assert
        Assert.Equal(1, result.TableResults[0].SkippedCount);
        _mockTargetClient.Verify(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task MigrateAsync_OwnerIdIncluded_ButNotInTargetMetadata_NotWritten()
    {
        // Arrange - an organisation-owned table has no ownerid column; naming it must not inject one
        SetupMetadata("rob_setting", CreateMetadata("rob_setting", "rob_settingid", "rob_name"));

        var record = new Entity("rob_setting", Guid.NewGuid());
        record["rob_name"] = "Setting";
        record["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        SetupSourceRecords("rob_setting", record);

        var captured = CaptureExecuteMultiple();

        // Act
        var result = await _migrator.MigrateAsync(CreateOwnerIncludedConfig(), dryRun: false, force: true);

        // Assert
        var upsert = Assert.IsType<UpsertRequest>(Assert.Single(Assert.Single(captured)));
        Assert.False(upsert.Target.Contains("ownerid"));
        Assert.Equal(0, result.TableResults[0].LookupsPatchedCount);
    }

    #endregion

    #region Helper Methods

    private RefDataMigrateConfig CreateConfig(string tableName, bool manageState = false)
    {
        return new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = tableName, ManageState = manageState }
            }
        };
    }

    private RefDataMigrateConfig CreateCreateOnlyConfig(string tableName, bool manageState = false)
    {
        return new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new() { LogicalName = tableName, ManageState = manageState, CreateOnly = true }
            }
        };
    }

    private List<OrganizationRequestCollection> CaptureExecuteMultiple()
    {
        var captured = new List<OrganizationRequestCollection>();
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Callback<OrganizationRequestCollection, bool>((reqs, _) => captured.Add(reqs))
            .Returns(CreateSuccessResponse(0));
        return captured;
    }

    private void SetupMetadata(string tableName, EntityMetadata metadata)
    {
        _mockTargetClient.Setup(c => c.GetEntityMetadata(tableName)).Returns(metadata);
    }

    private void SetupSourceRecords(string tableName, params Entity[] records)
    {
        var collection = new EntityCollection(records.ToList());
        _mockSourceClient.Setup(c => c.RetrieveRecords(tableName, It.IsAny<string?>())).Returns(collection);
    }

    private void SetupExecuteMultiple(ExecuteMultipleResponse response)
    {
        _mockTargetClient.Setup(c => c.ExecuteMultiple(It.IsAny<OrganizationRequestCollection>(), It.IsAny<bool>()))
            .Returns(response);
    }

    private EntityMetadata CreateMetadata(string entityName, string primaryKey, params string[] columnNames)
    {
        var attrs = columnNames.Select(c => CreateAttributeMetadata(c, true, true)).ToArray();
        return CreateEntityMetadata(entityName, primaryKey, attrs);
    }

    private EntityMetadata CreateEntityMetadata(string entityName, string primaryKey, params AttributeMetadata[] attributes)
    {
        var metadata = new EntityMetadata();

        // Set PrimaryIdAttribute via reflection (it's read-only)
        var primaryIdProp = typeof(EntityMetadata).GetProperty("PrimaryIdAttribute");
        primaryIdProp!.SetValue(metadata, primaryKey);

        // Set Attributes via reflection
        var attrField = typeof(EntityMetadata).GetField("_attributes",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        if (attrField != null)
        {
            attrField.SetValue(metadata, attributes);
        }
        else
        {
            // Try property setter via reflection
            var attrProp = typeof(EntityMetadata).GetProperty("Attributes");
            attrProp!.SetValue(metadata, attributes);
        }

        return metadata;
    }

    private AttributeMetadata CreateAttributeMetadata(string logicalName, bool isValidForCreate, bool isValidForUpdate)
    {
        var attr = new StringAttributeMetadata();

        var logicalNameProp = typeof(AttributeMetadata).GetProperty("LogicalName");
        logicalNameProp!.SetValue(attr, logicalName);

        var createProp = typeof(AttributeMetadata).GetProperty("IsValidForCreate");
        createProp!.SetValue(attr, (bool?)isValidForCreate);

        var updateProp = typeof(AttributeMetadata).GetProperty("IsValidForUpdate");
        updateProp!.SetValue(attr, (bool?)isValidForUpdate);

        return attr;
    }

    private ExecuteMultipleResponse CreateSuccessResponse(int count)
    {
        var response = new ExecuteMultipleResponse();

        // ExecuteMultipleResponse.Responses is read-only, set via Results
        var results = new ExecuteMultipleResponseItemCollection();
        response.Results["Responses"] = results;
        response.Results["IsFaulted"] = false;

        return response;
    }

    private ExecuteMultipleResponse CreateFaultedResponse(int faultIndex, string errorMessage)
    {
        var response = new ExecuteMultipleResponse();

        var results = new ExecuteMultipleResponseItemCollection();
        results.Add(new ExecuteMultipleResponseItem
        {
            RequestIndex = faultIndex,
            Fault = new OrganizationServiceFault { Message = errorMessage }
        });

        response.Results["Responses"] = results;
        response.Results["IsFaulted"] = true;

        return response;
    }

    private void SetupTargetRecords(string tableName, params Entity[] records)
    {
        var collection = new EntityCollection(records.ToList());
        _mockTargetClient.Setup(c => c.RetrieveRecords(tableName, It.IsAny<string?>())).Returns(collection);
    }

    private ManyToManyRelationshipMetadata CreateManyToManyMetadata(
        string schemaName, string intersectEntity,
        string entity1Name, string entity1Key,
        string entity2Name, string entity2Key)
    {
        var metadata = new ManyToManyRelationshipMetadata();

        typeof(ManyToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(metadata, schemaName);
        typeof(ManyToManyRelationshipMetadata).GetProperty("IntersectEntityName")!.SetValue(metadata, intersectEntity);
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity1LogicalName")!.SetValue(metadata, entity1Name);
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity1IntersectAttribute")!.SetValue(metadata, entity1Key);
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity2LogicalName")!.SetValue(metadata, entity2Name);
        typeof(ManyToManyRelationshipMetadata).GetProperty("Entity2IntersectAttribute")!.SetValue(metadata, entity2Key);

        return metadata;
    }

    #endregion
}
