using PowerApps.CLI.Services;
using Xunit;

namespace PowerApps.CLI.Tests.Services;

public class SystemFieldsTests
{
    private static readonly string[] ExpectedFields =
    {
        "createdby", "createdon", "createdonbehalfby",
        "modifiedby", "modifiedon", "modifiedonbehalfby",
        "ownerid", "owninguser", "owningteam", "owningbusinessunit", "organizationid",
        "versionnumber", "importsequencenumber", "overriddencreatedon",
        "timezoneruleversionnumber", "utcconversiontimezonecode"
    };

    [Fact]
    public void Default_ContainsExactlyTheExpectedFields()
    {
        Assert.Equal(
            ExpectedFields.OrderBy(f => f, StringComparer.Ordinal),
            SystemFields.Default.OrderBy(f => f, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("ownerid")]
    [InlineData("OwnerId")]
    [InlineData("OWNERID")]
    [InlineData("TimeZoneRuleVersionNumber")]
    [InlineData("UtcConversionTimeZoneCode")]
    [InlineData("OrganizationId")]
    public void Default_IsCaseInsensitive(string fieldName)
    {
        Assert.Contains(fieldName, SystemFields.Default);
    }

    [Theory]
    [InlineData("statecode")]
    [InlineData("statuscode")]
    [InlineData("name")]
    [InlineData("rob_name")]
    [InlineData("")]
    public void Default_DoesNotContainNonSystemFields(string fieldName)
    {
        Assert.DoesNotContain(fieldName, SystemFields.Default);
    }

    [Fact]
    public void Default_CannotBeModified()
    {
        var asCollection = Assert.IsAssignableFrom<ICollection<string>>(SystemFields.Default);

        Assert.True(asCollection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => asCollection.Add("rob_name"));
        Assert.Throws<NotSupportedException>(() => asCollection.Remove("ownerid"));
        Assert.Contains("ownerid", SystemFields.Default);
        Assert.DoesNotContain("rob_name", SystemFields.Default);
    }
}
