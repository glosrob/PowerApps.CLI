using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using PowerApps.CLI.Infrastructure;
using PowerApps.CLI.IntegrationTests.Infrastructure;
using PowerApps.CLI.Models;
using PowerApps.CLI.Services;
using Xunit;

namespace PowerApps.CLI.IntegrationTests.RefDataMigrate;

/// <summary>
/// Exercises refdata-migrate against the real integration environment as the target, with an
/// <see cref="InMemorySourceClient"/> standing in for the source. The point is to prove Dataverse
/// accepts what the migrator sends (null lookup patches, Update-based state changes), which the unit
/// tests can only assert at the request level.
/// </summary>
[Collection("Dataverse")]
[Trait("Category", "Integration")]
public class RefDataMigrateTests : IAsyncLifetime
{
    private readonly DataverseFixture _fixture;

    private static Guid _lookupTargetId;
    private static Guid _callerId;
    private static Guid? _otherOwnerId;

    // xrt_integrationothertest has no workflows, business rules or plugin steps registered on it, so these
    // tests don't depend on the state the process-manage fixtures leave xrt_integrationtest's processes in.
    private const string TestEntity = "xrt_integrationothertest";
    private const string LookupField = "xrt_parent";
    private const string LookupTargetEntity = TestEntity;
    private const string LookupTargetName = "Data Patch Test";
    private const string NamePrefix = "RefDataMigrate-IT-";

    private const int StateActive = 0;
    private const int StateInactive = 1;
    private const int StatusActive = 1;
    private const int StatusInactive = 2;

    // Fixed IDs so a run that dies before teardown is cleaned up by the next run's InitializeAsync
    private static readonly Guid ClearLookupId = new("7e57da7a-0119-4000-8000-000000000001");
    private static readonly Guid DeactivateId = new("7e57da7a-0119-4000-8000-000000000002");
    private static readonly Guid ReactivateId = new("7e57da7a-0119-4000-8000-000000000003");
    private static readonly Guid NewInactiveId = new("7e57da7a-0119-4000-8000-000000000004");
    private static readonly Guid RerunId = new("7e57da7a-0119-4000-8000-000000000005");
    private static readonly Guid CreateOnlyExistingId = new("7e57da7a-0119-4000-8000-000000000006");
    private static readonly Guid CreateOnlyNewId = new("7e57da7a-0119-4000-8000-000000000007");
    private static readonly Guid CreateOnlyForceId = new("7e57da7a-0119-4000-8000-000000000008");
    private static readonly Guid OwnerExistingId = new("7e57da7a-0119-4000-8000-000000000009");
    private static readonly Guid OwnerNewId = new("7e57da7a-0119-4000-8000-00000000000a");
    private static readonly Guid OwnerRerunId = new("7e57da7a-0119-4000-8000-00000000000b");
    private static readonly Guid OwnerNotIncludedId = new("7e57da7a-0119-4000-8000-00000000000c");

    private static readonly Guid[] AllTestIds =
    {
        ClearLookupId, DeactivateId, ReactivateId, NewInactiveId, RerunId,
        CreateOnlyExistingId, CreateOnlyNewId, CreateOnlyForceId,
        OwnerExistingId, OwnerNewId, OwnerRerunId, OwnerNotIncludedId
    };

    public RefDataMigrateTests(DataverseFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync()
    {
        if (_fixture.ConfigurationError is not null)
        {
            return Task.CompletedTask;
        }

        if (_lookupTargetId == Guid.Empty)
        {
            var records = _fixture.Client.RetrieveRecordsByFetchXml($@"<fetch count='1'>
  <entity name='{LookupTargetEntity}'>
    <attribute name='{LookupTargetEntity}id' />
    <filter>
      <condition attribute='xrt_name' operator='eq' value='{LookupTargetName}' />
    </filter>
  </entity>
</fetch>");

            if (records.Entities.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Lookup target '{LookupTargetName}' not found in {LookupTargetEntity} — ensure prerequisite data exists before running integration tests.");
            }

            _lookupTargetId = records.Entities[0].Id;
        }

        DeleteTestRecords();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        if (_fixture.ConfigurationError is null)
        {
            DeleteTestRecords();
        }

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // #114 — values cleared in source are cleared in target
    // -------------------------------------------------------------------------

    [SkippableFact]
    public async Task Migrate_LookupNullInSource_ClearsLookupInTargetAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);

        CreateTargetRecord(ClearLookupId, "ClearLookup", lookup: LookupTargetRef());
        var source = new InMemorySourceClient().AddRecord(SourceRecord(ClearLookupId, "ClearLookup"));

        var result = await MigrateAsync(source, manageState: false);

        AssertNoErrors(result);
        Assert.Equal(1, result.LookupsPatchedCount);
        Assert.Null(RetrieveTarget(ClearLookupId).GetAttributeValue<EntityReference>(LookupField));
    }

    // -------------------------------------------------------------------------
    // #116 — manageState via Update (not SetState), including reactivation
    // -------------------------------------------------------------------------

    [SkippableFact]
    public async Task Migrate_InactiveInSource_DeactivatesTargetAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);

        CreateTargetRecord(DeactivateId, "Deactivate");
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(DeactivateId, "Deactivate", StateInactive, StatusInactive));

        var result = await MigrateAsync(source, manageState: true);

        AssertNoErrors(result);
        Assert.Equal(1, result.StateChangesCount);
        AssertTargetState(DeactivateId, StateInactive, StatusInactive);
    }

    [SkippableFact]
    public async Task Migrate_ActiveInSource_ReactivatesTargetAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);

        CreateTargetRecord(ReactivateId, "Reactivate", inactive: true);
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(ReactivateId, "Reactivate", StateActive, StatusActive));

        var result = await MigrateAsync(source, manageState: true);

        AssertNoErrors(result);
        Assert.Equal(1, result.StateChangesCount);
        AssertTargetState(ReactivateId, StateActive, StatusActive);
    }

    [SkippableFact]
    public async Task Migrate_NewInactiveRecord_CreatesThenDeactivatesAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);

        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(NewInactiveId, "NewInactive", StateInactive, StatusInactive, LookupTargetRef()));

        var result = await MigrateAsync(source, manageState: true);

        AssertNoErrors(result);
        Assert.Equal(1, result.UpsertedCount);
        Assert.Equal(1, result.StateChangesCount);
        var target = RetrieveTarget(NewInactiveId);
        Assert.Equal(NamePrefix + "NewInactive", target.GetAttributeValue<string>("xrt_name"));
        Assert.Equal(_lookupTargetId, target.GetAttributeValue<EntityReference>(LookupField)?.Id);
        AssertTargetState(NewInactiveId, StateInactive, StatusInactive);
    }

    // -------------------------------------------------------------------------
    // Diff mode — a second run against an already-migrated target is a no-op
    // -------------------------------------------------------------------------

    [SkippableFact]
    public async Task Migrate_SecondRun_ReportsRecordUnchangedAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);

        CreateTargetRecord(RerunId, "Rerun", lookup: LookupTargetRef());
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(RerunId, "Rerun-Renamed", StateInactive, StatusInactive));

        var first = await MigrateAsync(source, manageState: true);
        AssertNoErrors(first);

        var second = await MigrateAsync(source, manageState: true);

        AssertNoErrors(second);
        Assert.Equal(1, second.SkippedCount);
        Assert.Equal(0, second.UpsertedCount);
        Assert.Equal(0, second.LookupsPatchedCount);
        Assert.Equal(0, second.StateChangesCount);
    }

    // -------------------------------------------------------------------------
    // #129 — createOnly seeds missing records and leaves existing ones untouched
    // -------------------------------------------------------------------------

    [SkippableFact]
    public async Task Migrate_CreateOnly_CreatesMissingAndLeavesExistingUntouchedAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);

        // Target already holds its own version: active, with a lookup. Source differs on every migrated
        // column (name, cleared lookup, inactive state) so any write to it would show up.
        CreateTargetRecord(CreateOnlyExistingId, "CreateOnly-Existing-Target", lookup: LookupTargetRef());
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(CreateOnlyExistingId, "CreateOnly-Existing-Source", StateInactive, StatusInactive))
            .AddRecord(SourceRecord(CreateOnlyNewId, "CreateOnly-New", StateInactive, StatusInactive, LookupTargetRef()));

        var result = await MigrateAsync(source, manageState: true, createOnly: true);

        AssertNoErrors(result);
        Assert.Equal(1, result.UpsertedCount);
        Assert.Equal(1, result.ExistingSkippedCount);
        Assert.Equal(1, result.LookupsPatchedCount);
        Assert.Equal(1, result.StateChangesCount);

        var existing = RetrieveTarget(CreateOnlyExistingId);
        Assert.Equal(NamePrefix + "CreateOnly-Existing-Target", existing.GetAttributeValue<string>("xrt_name"));
        Assert.Equal(_lookupTargetId, existing.GetAttributeValue<EntityReference>(LookupField)?.Id);
        AssertTargetState(CreateOnlyExistingId, StateActive, StatusActive);

        var created = RetrieveTarget(CreateOnlyNewId);
        Assert.Equal(NamePrefix + "CreateOnly-New", created.GetAttributeValue<string>("xrt_name"));
        Assert.Equal(_lookupTargetId, created.GetAttributeValue<EntityReference>(LookupField)?.Id);
        AssertTargetState(CreateOnlyNewId, StateInactive, StatusInactive);

        // A second run finds both records already present and writes nothing
        var second = await MigrateAsync(source, manageState: true, createOnly: true);

        AssertNoErrors(second);
        Assert.Equal(2, second.ExistingSkippedCount);
        Assert.Equal(0, second.UpsertedCount);
        Assert.Equal(0, second.LookupsPatchedCount);
        Assert.Equal(0, second.StateChangesCount);
    }

    [SkippableFact]
    public async Task Migrate_CreateOnlyWithForce_StillLeavesExistingUntouchedAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);

        CreateTargetRecord(CreateOnlyForceId, "CreateOnly-Force-Target");
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(CreateOnlyForceId, "CreateOnly-Force-Source"));

        var result = await MigrateAsync(source, manageState: false, createOnly: true, force: true);

        AssertNoErrors(result);
        Assert.Equal(0, result.UpsertedCount);
        Assert.Equal(1, result.ExistingSkippedCount);
        Assert.Equal(NamePrefix + "CreateOnly-Force-Target", RetrieveTarget(CreateOnlyForceId).GetAttributeValue<string>("xrt_name"));
    }

    // -------------------------------------------------------------------------
    // #143 — ownerid opted back in via includeFields
    // -------------------------------------------------------------------------

    [SkippableFact]
    public async Task Migrate_OwnerIncluded_ReassignsExistingTargetRecordAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);
        var otherOwnerId = RequireOtherOwner();

        CreateTargetRecord(OwnerExistingId, "Owner-Existing");
        Assert.Equal(_callerId, RetrieveTargetOwnerId(OwnerExistingId));
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(OwnerExistingId, "Owner-Existing", owner: UserRef(otherOwnerId)));

        var result = await MigrateAsync(source, manageState: false, includeOwner: true);

        AssertNoErrors(result);
        Assert.Equal(otherOwnerId, RetrieveTargetOwnerId(OwnerExistingId));
    }

    [SkippableFact]
    public async Task Migrate_OwnerIncluded_NewRecordCreatedWithSourceOwnerAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);
        var otherOwnerId = RequireOtherOwner();

        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(OwnerNewId, "Owner-New", owner: UserRef(otherOwnerId)));

        var result = await MigrateAsync(source, manageState: false, includeOwner: true);

        AssertNoErrors(result);
        Assert.Equal(1, result.UpsertedCount);
        Assert.Equal(NamePrefix + "Owner-New", RetrieveTarget(OwnerNewId).GetAttributeValue<string>("xrt_name"));
        Assert.Equal(otherOwnerId, RetrieveTargetOwnerId(OwnerNewId));
    }

    [SkippableFact]
    public async Task Migrate_OwnerIncluded_SecondRunWithSameOwnerReportsUnchangedAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);
        var otherOwnerId = RequireOtherOwner();

        CreateTargetRecord(OwnerRerunId, "Owner-Rerun");
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(OwnerRerunId, "Owner-Rerun", owner: UserRef(otherOwnerId)));

        var first = await MigrateAsync(source, manageState: false, includeOwner: true);
        AssertNoErrors(first);
        Assert.Equal(otherOwnerId, RetrieveTargetOwnerId(OwnerRerunId));

        var second = await MigrateAsync(source, manageState: false, includeOwner: true);

        AssertNoErrors(second);
        Assert.Equal(1, second.SkippedCount);
        Assert.Equal(0, second.UpsertedCount);
        Assert.Equal(0, second.LookupsPatchedCount);
        Assert.Equal(otherOwnerId, RetrieveTargetOwnerId(OwnerRerunId));
    }

    [SkippableFact]
    public async Task Migrate_OwnerNotIncluded_LeavesTargetOwnerUnchangedAsync()
    {
        Skip.If(_fixture.ConfigurationError is not null, _fixture.ConfigurationError);
        var otherOwnerId = RequireOtherOwner();

        CreateTargetRecord(OwnerNotIncludedId, "Owner-NotIncluded");
        var source = new InMemorySourceClient()
            .AddRecord(SourceRecord(OwnerNotIncludedId, "Owner-NotIncluded", owner: UserRef(otherOwnerId)));

        var result = await MigrateAsync(source, manageState: false);

        AssertNoErrors(result);
        Assert.Equal(_callerId, RetrieveTargetOwnerId(OwnerNotIncludedId));
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private async Task<TableMigrationResult> MigrateAsync(
        InMemorySourceClient source, bool manageState, bool createOnly = false, bool force = false, bool includeOwner = false)
    {
        // IncludeFields scopes the run to the columns these tests control. The hand-built source records
        // don't carry every column Dataverse defaults on create, and since #114 diff mode would clear any
        // target-only value — correct for a real source, but noise here.
        var config = new RefDataMigrateConfig
        {
            Tables = new List<MigrateTableConfig>
            {
                new()
                {
                    LogicalName = TestEntity,
                    ManageState = manageState,
                    CreateOnly = createOnly,
                    IncludeFields = includeOwner
                        ? new List<string> { "xrt_name", LookupField, "ownerid" }
                        : new List<string> { "xrt_name", LookupField }
                }
            }
        };

        var migrator = new RefDataMigrator(new ConsoleLogger(), source, _fixture.Client);
        var summary = await migrator.MigrateAsync(config, dryRun: false, force: force);
        return Assert.Single(summary.TableResults);
    }

    private static Entity SourceRecord(
        Guid id, string name, int? state = null, int? status = null, EntityReference? lookup = null, EntityReference? owner = null)
    {
        var record = new Entity(TestEntity, id)
        {
            ["xrt_name"] = NamePrefix + name,
            [LookupField] = lookup
        };

        if (owner is not null)
        {
            record["ownerid"] = owner;
        }

        if (state.HasValue)
        {
            record["statecode"] = new OptionSetValue(state.Value);
        }
        if (status.HasValue)
        {
            record["statuscode"] = new OptionSetValue(status.Value);
        }

        return record;
    }

    private void CreateTargetRecord(Guid id, string name, EntityReference? lookup = null, bool inactive = false)
    {
        var record = new Entity(TestEntity, id)
        {
            ["xrt_name"] = NamePrefix + name
        };
        if (lookup is not null)
        {
            record[LookupField] = lookup;
        }
        _fixture.Client.Execute(new CreateRequest { Target = record });

        // Records can't be created inactive, so deactivate as a separate step
        if (inactive)
        {
            _fixture.Client.Execute(new UpdateRequest
            {
                Target = new Entity(TestEntity, id)
                {
                    ["statecode"] = new OptionSetValue(StateInactive),
                    ["statuscode"] = new OptionSetValue(StatusInactive)
                }
            });
        }
    }

    private Entity RetrieveTarget(Guid id)
    {
        var response = (RetrieveResponse)_fixture.Client.Execute(new RetrieveRequest
        {
            Target = new EntityReference(TestEntity, id),
            ColumnSet = new ColumnSet("xrt_name", LookupField, "statecode", "statuscode")
        });
        return response.Entity;
    }

    private Guid RetrieveTargetOwnerId(Guid id)
    {
        var response = (RetrieveResponse)_fixture.Client.Execute(new RetrieveRequest
        {
            Target = new EntityReference(TestEntity, id),
            ColumnSet = new ColumnSet("ownerid")
        });
        return response.Entity.GetAttributeValue<EntityReference>("ownerid").Id;
    }

    private void AssertTargetState(Guid id, int expectedState, int expectedStatus)
    {
        var target = RetrieveTarget(id);
        Assert.Equal(expectedState, target.GetAttributeValue<OptionSetValue>("statecode").Value);
        Assert.Equal(expectedStatus, target.GetAttributeValue<OptionSetValue>("statuscode").Value);
    }

    private static void AssertNoErrors(TableMigrationResult result)
    {
        Assert.True(result.Errors.Count == 0,
            "Migration reported errors: " + string.Join("; ", result.Errors.Select(e => $"[{e.Phase}] {e.ErrorMessage}")));
    }

    private static EntityReference LookupTargetRef() => new(LookupTargetEntity, _lookupTargetId);

    private static EntityReference UserRef(Guid userId) => new("systemuser", userId);

    /// <summary>
    /// Returns a second owner for the ownerid tests, skipping the test if the environment has none.
    /// Discovered at runtime so no user from any environment is hard-coded here.
    /// </summary>
    private Guid RequireOtherOwner()
    {
        if (_callerId == Guid.Empty)
        {
            _callerId = ((WhoAmIResponse)_fixture.Client.Execute(new WhoAmIRequest())).UserId;
        }

        if (_otherOwnerId is null)
        {
            // An enabled, interactive, non-application user with at least one security role can own
            // a user-owned record. Ordered for a stable pick across runs.
            var users = _fixture.Client.RetrieveRecordsByFetchXml($@"<fetch count='1'>
  <entity name='systemuser'>
    <attribute name='systemuserid' />
    <order attribute='createdon' />
    <filter>
      <condition attribute='isdisabled' operator='eq' value='0' />
      <condition attribute='accessmode' operator='eq' value='0' />
      <condition attribute='applicationid' operator='null' />
      <condition attribute='systemuserid' operator='ne' value='{_callerId}' />
    </filter>
    <link-entity name='systemuserroles' from='systemuserid' to='systemuserid' link-type='inner' />
  </entity>
</fetch>");

            _otherOwnerId = users.Entities.Count > 0 ? users.Entities[0].Id : Guid.Empty;
        }

        Skip.If(_otherOwnerId == Guid.Empty,
            "The ownerid tests need a second owner in the integration environment: an enabled, interactive " +
            "(accessmode 0), non-application systemuser other than the integration app user, with at least one security role.");

        return _otherOwnerId!.Value;
    }

    private void DeleteTestRecords()
    {
        foreach (var id in AllTestIds)
        {
            try
            {
                _fixture.Client.Execute(new DeleteRequest { Target = new EntityReference(TestEntity, id) });
            }
            catch (System.ServiceModel.FaultException<OrganizationServiceFault>)
            {
                // Not present — nothing to clean up
            }
        }
    }
}
