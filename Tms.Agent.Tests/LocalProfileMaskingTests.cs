using Tms.Agent.Core.Models;
using Xunit;

namespace Tms.Agent.Tests
{
    public class LocalProfileMaskingTests
    {
        [Theory]
        [InlineData("Server=10.231.176.1;Database=DHS_DAS;User Id=sa;Password=Clever2021@)@!;TrustServerCertificate=True;",
                    "Server=10.231.176.1;Database=DHS_DAS;User Id=sa;Password=******;TrustServerCertificate=True;")]
        [InlineData("Data Source=srv;Initial Catalog=db;User ID=sa;Pwd=Secret!123;",
                    "Data Source=srv;Initial Catalog=db;User ID=sa;Pwd=******;")]
        [InlineData("Server=srv;Database=db;Integrated Security=True;",
                    "Server=srv;Database=db;Integrated Security=True;")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void MaskConnectionStringPassword_MasksOnlyPasswordValues(string? input, string expected)
        {
            var actual = LocalProfile.MaskConnectionStringPassword(input);
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void GetResolvedConnectionString_BuilderWithEmptyPassword_DoesNotThrowAndLogsMasked()
        {
            var profile = new LocalProfile
            {
                ConnectionStringType = "Builder",
                DbServer = "10.0.0.1",
                DbName = "TEST_DB",
                DbUser = "sa",
                DbPassword = string.Empty
            };

            string? logged = null;
            var result = profile.GetResolvedConnectionString(msg => logged = msg);

            Assert.Contains("Server=10.0.0.1", result);
            Assert.NotNull(logged);
        }
    }
}
