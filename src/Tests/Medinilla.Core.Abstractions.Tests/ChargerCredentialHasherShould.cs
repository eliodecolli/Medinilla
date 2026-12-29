using System.Text;
using Medinilla.Core.Abstractions.Security;

namespace Medinilla.Core.Abstractions.Tests;

public class ChargerCredentialHasherShould
{
    [Fact]
    public void HashThePasswordAndRejectAWrongPassword()
    {
        var password = Encoding.UTF8.GetBytes("0123456789abcdef");

        var record = ChargerCredentialHasher.Create(password);

        Assert.Equal(1, record.Version);
        Assert.False(record.Revoked);
        Assert.Equal(16, record.Salt.Length);
        Assert.Equal(32, record.Hash.Length);
        Assert.Equal(100_000, record.Iterations);
        Assert.True(ChargerCredentialHasher.Verify(record, password));
        Assert.False(ChargerCredentialHasher.Verify(record, Encoding.UTF8.GetBytes("0123456789abcdeX")));
    }
}
