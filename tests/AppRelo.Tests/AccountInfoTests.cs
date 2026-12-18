using AppRelo.Core;

namespace AppRelo.Tests;

public class AccountInfoTests
{
    [Theory]
    [InlineData(@"PC\Alice", @"PC\Alice", false)]
    [InlineData(@"PC\Alice", @"pc\alice", false)]
    [InlineData(@"PC\Alice", @"PC\Bob", true)]
    [InlineData(@"PC\Alice", @"OTHER\Alice", true)]
    [InlineData(@"PC\Alice", "Alice", false)]
    [InlineData(@"PC\Alice", "", false)]
    [InlineData("", "", false)]
    public void Accounts_are_compared_by_user_and_domain(string a, string b, bool differ)
        => Assert.Equal(differ, AccountInfo.Differ(a, b));

    [Fact]
    public void The_running_account_can_be_read()
        => Assert.False(string.IsNullOrWhiteSpace(AccountInfo.Process()));
}
