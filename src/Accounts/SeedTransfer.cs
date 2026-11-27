using MariesWonderland.Data;
using MariesWonderland.Models.Entities;

namespace MariesWonderland.Accounts;

/// <summary>
/// The dev button on the transfer page (shown with <c>DevMode:TransferSeedSave</c>): puts the seed save
/// (<c>Server:Data:UserDataPath</c>) under the waiting device and links the page's token to it, so the game's
/// <c>TransferUser</c> then signs the device in like after a typed code. Transferring again resets the save.
/// </summary>
public sealed class SeedTransfer(UserDataStore store, UserDataSeeder seeder, AccountStore accounts)
{
    public LinkResult LinkSeedSave(string tokenValue)
    {
        if (accounts.TransferTokenProblem(tokenValue) is { } problem)
        {
            return new LinkResult(problem);
        }

        DarkUserMemoryDatabase seededDb = seeder.LoadFromFiles();
        if (seededDb.EntityIUser.Count == 0)
        {
            return new LinkResult(LinkOutcome.NoSeedSave);
        }

        string uuid = accounts.FindToken(tokenValue)!.DeviceUuid;
        long userId = store.SeedUserFromDatabase(uuid, seededDb);
        accounts.EnsureAccount(userId, AccountOrigin.Seed);
        return accounts.LinkTransferDirect(tokenValue, userId);
    }
}
