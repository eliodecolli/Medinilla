using System.Text;
using Grpc.Core;
using Medinilla.Adapters.Grpc.Contracts.Provisioning;
using Medinilla.Adapters.Grpc.Services;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Medinilla.Adapters.Grpc.Tests;

public class ProvisioningGrpcShould : IDisposable
{
    private readonly FakeProvisioningService _service = new();
    private readonly ServiceProvider _provider;
    private readonly ProvisioningGrpc _grpc;

    public ProvisioningGrpcShould()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IChargerProvisioningService>(_service);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _grpc = new ProvisioningGrpc(NullLogger<ProvisioningGrpc>.Instance, _provider);
    }

    [Fact]
    public async Task GenerateATwentyByteHexPasswordWhenNoneIsGiven()
    {
        var response = await _grpc.SetChargerPassword(
            new SetChargerPasswordRequest { ClientIdentifier = "station-1" },
            null!);

        Assert.Equal(2, response.Version);
        Assert.True(response.Propagated);
        Assert.NotNull(_service.LastPassword);
        Assert.Equal(20, _service.LastPassword.Length);
        Assert.Equal(40, response.PasswordHex.Length);
        Assert.Equal(_service.LastPassword, Convert.FromHexString(response.PasswordHex));
        Assert.Empty(response.PasswordText);
    }

    [Fact]
    public async Task GenerateFortyTypeableTextCharactersWhenTextFormatIsRequested()
    {
        var response = await _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = "station-1",
                Format = PasswordFormat.Text40,
            },
            null!);

        Assert.NotNull(_service.LastPassword);
        Assert.Equal(40, _service.LastPassword.Length);
        Assert.Equal(40, response.PasswordText.Length);
        Assert.All(response.PasswordText, c => Assert.True(char.IsAsciiLetterOrDigit(c)));
        Assert.Equal(Encoding.UTF8.GetBytes(response.PasswordText), _service.LastPassword);
        Assert.Equal(_service.LastPassword, Convert.FromHexString(response.PasswordHex));
    }

    [Fact]
    public async Task AcceptHexAndTextPasswordsAndEchoTextOnlyWhenItWasGivenAsText()
    {
        var keyBytes = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var hex = Convert.ToHexString(keyBytes);
        var hexResponse = await _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = "station-1",
                PasswordHex = hex,
            },
            null!);

        Assert.Equal(keyBytes, _service.LastPassword);
        Assert.Equal(hex.ToLowerInvariant(), hexResponse.PasswordHex);
        Assert.Empty(hexResponse.PasswordText);

        const string text = "a-typeable-password-123";
        var textResponse = await _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = "station-1",
                PasswordText = text,
            },
            null!);

        Assert.Equal(Encoding.UTF8.GetBytes(text), _service.LastPassword);
        Assert.Equal(text, textResponse.PasswordText);
        Assert.Equal(Convert.ToHexString(_service.LastPassword).ToLowerInvariant(), textResponse.PasswordHex);
    }

    [Fact]
    public async Task CreateAnAccountAndReturnItsId()
    {
        var response = await _grpc.CreateAccount(
            new CreateAccountRequest { Name = "Account" },
            null!);

        Assert.Equal("Account", _service.LastAccountName);
        Assert.Equal(_service.AccountId.ToString("D"), response.AccountId);
    }

    [Fact]
    public async Task CreateAChargerAndMapItsResult()
    {
        var chargerId = Guid.NewGuid();
        var accountId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        _service.CreateChargerResult = new ChargerProvisionedResult(chargerId, 5, Propagated: false);
        var password = Enumerable.Range(10, 16).Select(i => (byte)i).ToArray();

        var response = await _grpc.CreateCharger(
            new CreateChargerRequest
            {
                AccountId = accountId.ToString("D"),
                ClientIdentifier = "station-1",
                PasswordHex = Convert.ToHexString(password),
            },
            null!);

        Assert.Equal(accountId, _service.LastAccountId);
        Assert.Equal("station-1", _service.LastChargerId);
        Assert.Equal(password, _service.LastPassword);
        Assert.Equal(chargerId.ToString("D"), response.Id);
        Assert.Equal("station-1", response.ClientIdentifier);
        Assert.Equal(accountId.ToString("D"), response.AccountId);
        Assert.Equal(Convert.ToHexString(password).ToLowerInvariant(), response.PasswordHex);
        Assert.Empty(response.PasswordText);
        Assert.Equal(5, response.Version);
        Assert.False(response.Propagated);
    }

    [Fact]
    public async Task RevokeTheCredentialAndMapItsResult()
    {
        _service.RevokeResult = new ChargerCredentialChangeResult(3, Propagated: false);

        var response = await _grpc.RevokeChargerCredential(
            new RevokeChargerCredentialRequest { ClientIdentifier = "station-1" },
            null!);

        Assert.Equal("station-1", _service.LastChargerId);
        Assert.Equal(3, response.Version);
        Assert.False(response.Propagated);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(41)]
    public async Task RejectPasswordsOutsideSixteenToFortyBytes(int length)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(() => _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = "station-1",
                PasswordText = new string('a', length),
            },
            null!));

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        Assert.Equal(0, _service.Calls);
    }

    [Theory]
    [InlineData("badhex", "")]
    [InlineData("0", "")]
    [InlineData("000102030405060708090a0b0c0d0e0f", "0123456789abcdef")]
    public async Task RejectMalformedPasswordInput(string passwordHex, string passwordText)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(() => _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = "station-1",
                PasswordHex = passwordHex,
                PasswordText = passwordText,
            },
            null!));

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        Assert.Equal(0, _service.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a:b")]
    [InlineData("a|b")]
    [InlineData("a\nb")]
    [InlineData("1234567890123456789012345678901234567890123456789")]
    public async Task RejectInvalidIdentities(string identity)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(() => _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = identity,
                PasswordText = "0123456789abcdef",
            },
            null!));

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
        Assert.Equal(0, _service.Calls);
    }

    [Fact]
    public async Task RejectAnInvalidAccountIdOrNonEmptyAccountId()
    {
        var invalid = await Assert.ThrowsAsync<RpcException>(() => _grpc.CreateCharger(
            new CreateChargerRequest
            {
                AccountId = "not-a-guid",
                ClientIdentifier = "station-1",
                PasswordText = "0123456789abcdef",
            },
            null!));
        Assert.Equal(StatusCode.InvalidArgument, invalid.StatusCode);

        var empty = await Assert.ThrowsAsync<RpcException>(() => _grpc.CreateCharger(
            new CreateChargerRequest
            {
                AccountId = Guid.Empty.ToString("D"),
                ClientIdentifier = "station-1",
                PasswordText = "0123456789abcdef",
            },
            null!));
        Assert.Equal(StatusCode.InvalidArgument, empty.StatusCode);
        Assert.Equal(0, _service.Calls);
    }

    [Fact]
    public async Task MapDuplicateIdentitiesToAlreadyExists()
    {
        _service.CreateAccountException = new DuplicateIdentityException("Account");
        var account = await Assert.ThrowsAsync<RpcException>(() => _grpc.CreateAccount(
            new CreateAccountRequest { Name = "Account" },
            null!));
        Assert.Equal(StatusCode.AlreadyExists, account.StatusCode);

        _service.CreateChargerException = new DuplicateIdentityException("station-1");
        var charger = await Assert.ThrowsAsync<RpcException>(() => _grpc.CreateCharger(
            new CreateChargerRequest
            {
                AccountId = _service.AccountId.ToString("D"),
                ClientIdentifier = "station-1",
                PasswordText = "0123456789abcdef",
            },
            null!));
        Assert.Equal(StatusCode.AlreadyExists, charger.StatusCode);
    }

    [Fact]
    public async Task MapUnknownAccountsAndChargersToNotFound()
    {
        _service.CreateChargerException = new AccountNotFoundException(Guid.NewGuid());
        var account = await Assert.ThrowsAsync<RpcException>(() => _grpc.CreateCharger(
            new CreateChargerRequest
            {
                AccountId = _service.AccountId.ToString("D"),
                ClientIdentifier = "station-1",
                PasswordText = "0123456789abcdef",
            },
            null!));
        Assert.Equal(StatusCode.NotFound, account.StatusCode);

        _service.SetException = new ChargerNotFoundException("station-1");
        var charger = await Assert.ThrowsAsync<RpcException>(() => _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = "station-1",
                PasswordText = "0123456789abcdef",
            },
            null!));
        Assert.Equal(StatusCode.NotFound, charger.StatusCode);
    }

    [Fact]
    public async Task MapProvisioningConflictsToAborted()
    {
        _service.SetException = new ProvisioningConflictException("conflict");

        var exception = await Assert.ThrowsAsync<RpcException>(() => _grpc.SetChargerPassword(
            new SetChargerPasswordRequest
            {
                ClientIdentifier = "station-1",
                PasswordText = "0123456789abcdef",
            },
            null!));

        Assert.Equal(StatusCode.Aborted, exception.StatusCode);
    }

    public void Dispose() => _provider.Dispose();

    private sealed class FakeProvisioningService : IChargerProvisioningService
    {
        public Guid AccountId { get; init; } = Guid.NewGuid();
        public string? LastAccountName { get; private set; }
        public Guid? LastAccountId { get; private set; }
        public string? LastChargerId { get; private set; }
        public byte[]? LastPassword { get; private set; }
        public int Calls { get; private set; }

        public Exception? CreateAccountException { get; set; }
        public Exception? CreateChargerException { get; set; }
        public Exception? SetException { get; set; }

        public ChargerProvisionedResult CreateChargerResult { get; set; } =
            new(Guid.NewGuid(), 1, true);

        public ChargerCredentialChangeResult SetResult { get; set; } = new(2, true);
        public ChargerCredentialChangeResult RevokeResult { get; set; } = new(3, true);

        public Task<Guid> CreateAccountAsync(string name, CancellationToken ct = default)
        {
            Calls++;
            LastAccountName = name;
            if (CreateAccountException is not null)
            {
                throw CreateAccountException;
            }
            return Task.FromResult(AccountId);
        }

        public Task<ChargerProvisionedResult> CreateChargerAsync(
            Guid accountId,
            string clientIdentifier,
            byte[] password,
            CancellationToken ct = default)
        {
            Calls++;
            LastAccountId = accountId;
            LastChargerId = clientIdentifier;
            LastPassword = password;
            if (CreateChargerException is not null)
            {
                throw CreateChargerException;
            }
            return Task.FromResult(CreateChargerResult);
        }

        public Task<ChargerCredentialChangeResult> SetPasswordAsync(
            string clientIdentifier,
            byte[] password,
            CancellationToken ct = default)
        {
            Calls++;
            LastChargerId = clientIdentifier;
            LastPassword = password;
            if (SetException is not null)
            {
                throw SetException;
            }
            return Task.FromResult(SetResult);
        }

        public Task<ChargerCredentialChangeResult> RevokeCredentialAsync(
            string clientIdentifier,
            CancellationToken ct = default)
        {
            Calls++;
            LastChargerId = clientIdentifier;
            return Task.FromResult(RevokeResult);
        }
    }
}
