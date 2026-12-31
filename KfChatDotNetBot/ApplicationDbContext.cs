using KfChatDotNetBot.Models.DbModels;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot;

public class ApplicationDbContext : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder builder)
    {
        builder.UseSqlite("Data Source=db.sqlite");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImageDbModel>()
            .OwnsOne(p => p.Metadata, b => b.ToJson());

        modelBuilder.Entity<KasinoShopProfileDbModel>(entity =>
        {
            entity.HasIndex(p => p.UserId).IsUnique();
            entity.HasOne(p => p.User)
                .WithMany()
                .HasForeignKey(p => p.UserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.OwnsOne(p => p.StateData, sd =>
            {
                sd.ToJson();
                sd.OwnsOne(s => s.StatTracker, st =>
                {
                    st.OwnsMany(x => x.GameStats);
                });
                sd.OwnsMany(s => s.ShoeMarketOffers);
            });
        });

        modelBuilder.Entity<KasinoShopProfileLoanDbModel>(entity =>
        {
            entity.HasOne(l => l.Borrower)
                .WithMany(p => p.LoansTaken)
                .HasForeignKey(l => l.BorrowerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Lender)
                .WithMany(p => p.LoansOwed)
                .HasForeignKey(l => l.LenderId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<KasinoShopProfileAssetDbModel>(entity =>
        {
            entity.HasOne(a => a.Profile)
                .WithMany(p => p.Assets)
                .HasForeignKey(a => a.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(a => a.Investment)
                .WithOne(i => i.Asset)
                .HasForeignKey<KasinoShopProfileAssetInvestmentDbModel>(i => i.AssetId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(a => a.ValueChangeReports)
                .WithOne(v => v.Asset)
                .HasForeignKey(v => v.AssetId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public DbSet<UserDbModel> Users { get; set; }
    public DbSet<JuicerDbModel> Juicers { get; set; }
    public DbSet<SettingDbModel> Settings { get; set; }
    public DbSet<HowlggBetsDbModel> HowlggBets { get; set; }
    public DbSet<RainbetBetsDbModel> RainbetBets { get; set; }
    public DbSet<TwitchViewCountDbModel> TwitchViewCounts { get; set; }
    public DbSet<ChipsggBetDbModel> ChipsggBets { get; set; }
    public DbSet<ImageDbModel> Images { get; set; }
    public DbSet<UserWhoWasDbModel> UsersWhoWere { get; set; }
    // public DbSet<PocketWatchAddressDbModel> PocketWatchAddresses { get; set; }
    // public DbSet<PocketWatchTransactionDbModel> PocketWatchTransactions { get; set; }
    public DbSet<MomDbModel> Moms { get; set; }
    public DbSet<StreamDbModel> Streams { get; set; }
    public DbSet<GamblerDbModel> Gamblers { get; set; }
    public DbSet<TransactionDbModel> Transactions { get; set; }
    public DbSet<WagerDbModel> Wagers { get; set; }
    public DbSet<GamblerExclusionDbModel> Exclusions { get; set; }
    public DbSet<GamblerPerkDbModel> Perks { get; set; }
    public DbSet<KasinoShopProfileDbModel> KasinoShopProfiles { get; set; }
    public DbSet<KasinoShopProfileLoanDbModel> KasinoShopLoans { get; set; }
    public DbSet<KasinoShopProfileAssetDbModel> KasinoShopAssets { get; set; }
    public DbSet<KasinoShopProfileAssetInvestmentDbModel> KasinoShopInvestments { get; set; }
    public DbSet<KasinoShopProfileAssetValueChangeDbModel> KasinoShopAssetValueChanges { get; set; }
}
