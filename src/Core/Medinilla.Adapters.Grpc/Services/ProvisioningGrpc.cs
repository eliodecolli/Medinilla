using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Medinilla.Adapters.Grpc.Contracts.Provisioning;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Adapters.Grpc.Services;

internal sealed class ProvisioningGrpc(
    ILogger<ProvisioningGrpc> log,
    IServiceProvider serviceProvider) : ProvisioningService.ProvisioningServiceBase
{
    private const int MinPasswordBytes = 16;
    private const int MaxPasswordBytes = 40;
    private const int GeneratedHexBytes = 20;
    private const string TextAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public override async Task<CreateAccountResponse> CreateAccount(
        CreateAccountRequest request,
        ServerCallContext context)
    {
        ValidateIdentity(request.Name, "name");
        var ct = context?.CancellationToken ?? CancellationToken.None;

        var accountId = await ExecuteAsync(
            nameof(CreateAccount),
            request.Name,
            async service => await service.CreateAccountAsync(request.Name, ct));

        log.LogInformation("Provisioning CreateAccount name={Name}", request.Name);
        return new CreateAccountResponse
        {
            AccountId = accountId.ToString("D"),
        };
    }

    public override async Task<CreateChargerResponse> CreateCharger(
        CreateChargerRequest request,
        ServerCallContext context)
    {
        ValidateIdentity(request.ClientIdentifier, "client_identifier");
        if (!Guid.TryParse(request.AccountId, out var accountId) || accountId == Guid.Empty)
        {
            throw InvalidArgument("account_id must be a valid, non-empty GUID.");
        }

        var password = ResolvePassword(request.PasswordHex, request.PasswordText, request.Format);
        var ct = context?.CancellationToken ?? CancellationToken.None;
        var result = await ExecuteAsync(
            nameof(CreateCharger),
            request.ClientIdentifier,
            async service => await service.CreateChargerAsync(
                accountId,
                request.ClientIdentifier,
                password.Bytes,
                ct));

        log.LogInformation(
            "Provisioning CreateCharger ci={ClientIdentifier} account={AccountId}",
            request.ClientIdentifier,
            accountId);
        return new CreateChargerResponse
        {
            Id = result.ChargerId.ToString("D"),
            ClientIdentifier = request.ClientIdentifier,
            AccountId = accountId.ToString("D"),
            PasswordHex = ToHex(password.Bytes),
            PasswordText = password.Text ?? string.Empty,
            Version = result.Version,
            Propagated = result.Propagated,
        };
    }

    public override async Task<SetChargerPasswordResponse> SetChargerPassword(
        SetChargerPasswordRequest request,
        ServerCallContext context)
    {
        ValidateIdentity(request.ClientIdentifier, "client_identifier");
        var password = ResolvePassword(request.PasswordHex, request.PasswordText, request.Format);
        var ct = context?.CancellationToken ?? CancellationToken.None;

        var result = await ExecuteAsync(
            nameof(SetChargerPassword),
            request.ClientIdentifier,
            async service => await service.SetPasswordAsync(
                request.ClientIdentifier,
                password.Bytes,
                ct));

        log.LogInformation(
            "Provisioning SetChargerPassword ci={ClientIdentifier}",
            request.ClientIdentifier);
        return new SetChargerPasswordResponse
        {
            PasswordHex = ToHex(password.Bytes),
            PasswordText = password.Text ?? string.Empty,
            Version = result.Version,
            Propagated = result.Propagated,
        };
    }

    public override async Task<RevokeChargerCredentialResponse> RevokeChargerCredential(
        RevokeChargerCredentialRequest request,
        ServerCallContext context)
    {
        ValidateIdentity(request.ClientIdentifier, "client_identifier");
        var ct = context?.CancellationToken ?? CancellationToken.None;

        var result = await ExecuteAsync(
            nameof(RevokeChargerCredential),
            request.ClientIdentifier,
            async service => await service.RevokeCredentialAsync(
                request.ClientIdentifier,
                ct));

        log.LogInformation(
            "Provisioning RevokeChargerCredential ci={ClientIdentifier}",
            request.ClientIdentifier);
        return new RevokeChargerCredentialResponse
        {
            Version = result.Version,
            Propagated = result.Propagated,
        };
    }

    private async Task<T> ExecuteAsync<T>(
        string operation,
        string identity,
        Func<IChargerProvisioningService, Task<T>> action)
    {
        try
        {
            using var scope = serviceProvider.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IChargerProvisioningService>();
            return await action(service);
        }
        catch (DuplicateIdentityException ex)
        {
            log.LogWarning("{Operation} ci={Identity}: {Message}", operation, identity, ex.Message);
            throw new RpcException(new Status(StatusCode.AlreadyExists, ex.Message));
        }
        catch (AccountNotFoundException ex)
        {
            log.LogWarning("{Operation} ci={Identity}: {Message}", operation, identity, ex.Message);
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (ChargerNotFoundException ex)
        {
            log.LogWarning("{Operation} ci={Identity}: {Message}", operation, identity, ex.Message);
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (ProvisioningConflictException ex)
        {
            log.LogWarning("{Operation} ci={Identity}: {Message}", operation, identity, ex.Message);
            throw new RpcException(new Status(StatusCode.Aborted, ex.Message));
        }
        catch (ArgumentException ex)
        {
            log.LogWarning("{Operation} ci={Identity}: {Message}", operation, identity, ex.Message);
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
        catch (Exception ex)
        {
            log.LogError(ex, "{Operation} ci={Identity}: provisioning failed", operation, identity);
            throw new RpcException(new Status(StatusCode.Internal, "Provisioning request failed."));
        }
    }

    private static (byte[] Bytes, string? Text) ResolvePassword(
        string passwordHex,
        string passwordText,
        PasswordFormat format)
    {
        var hasHex = !string.IsNullOrEmpty(passwordHex);
        var hasText = !string.IsNullOrEmpty(passwordText);
        if (hasHex && hasText)
        {
            throw InvalidArgument("Specify only one of password_hex and password_text.");
        }

        byte[] bytes;
        string? text = null;
        if (hasHex)
        {
            try
            {
                bytes = Convert.FromHexString(passwordHex);
            }
            catch (FormatException)
            {
                throw InvalidArgument("password_hex must be valid hexadecimal.");
            }
        }
        else if (hasText)
        {
            bytes = Encoding.UTF8.GetBytes(passwordText);
            text = passwordText;
        }
        else if (format == PasswordFormat.Text40)
        {
            text = GenerateTextPassword(MaxPasswordBytes);
            bytes = Encoding.UTF8.GetBytes(text);
        }
        else
        {
            bytes = RandomNumberGenerator.GetBytes(GeneratedHexBytes);
        }

        if (bytes.Length is < MinPasswordBytes or > MaxPasswordBytes)
        {
            throw InvalidArgument("Password must be between 16 and 40 bytes.");
        }

        return (bytes, text);
    }

    private static string GenerateTextPassword(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = TextAlphabet[RandomNumberGenerator.GetInt32(TextAlphabet.Length)];
        }
        return new string(chars);
    }

    private static void ValidateIdentity(string? value, string field)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > 48
            || value.Any(c => c is ':' or '|' || char.IsControl(c)))
        {
            throw InvalidArgument(
                $"{field} must be 1 to 48 characters without ':', '|' or control characters.");
        }
    }

    private static string ToHex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    private static RpcException InvalidArgument(string message) =>
        new(new Status(StatusCode.InvalidArgument, message));
}
