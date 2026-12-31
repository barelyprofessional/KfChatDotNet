using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KfChatDotNetBot.Migrations
{
    /// <inheritdoc />
    public partial class KasinoShop : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "KasinoShopProfiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    LastGamblerId = table.Column<int>(type: "INTEGER", nullable: true),
                    Difficulty = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<ulong>(type: "INTEGER", nullable: false),
                    KryptoBalance = table.Column<decimal>(type: "TEXT", nullable: false),
                    StateData = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KasinoShopProfiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KasinoShopProfiles_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KasinoShopAssets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    OriginalValue = table.Column<decimal>(type: "TEXT", nullable: false),
                    CurrentValue = table.Column<decimal>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    AssetType = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<ulong>(type: "INTEGER", nullable: false),
                    Acquired = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    AcquiredUnixEpochSeconds = table.Column<long>(type: "INTEGER", nullable: false),
                    AssetSubType = table.Column<int>(type: "INTEGER", nullable: true),
                    Extra = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KasinoShopAssets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KasinoShopAssets_KasinoShopProfiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "KasinoShopProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KasinoShopLoans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BorrowerId = table.Column<int>(type: "INTEGER", nullable: false),
                    LenderId = table.Column<int>(type: "INTEGER", nullable: false),
                    BorrowerGamblerId = table.Column<int>(type: "INTEGER", nullable: true),
                    LenderGamblerId = table.Column<int>(type: "INTEGER", nullable: true),
                    Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                    InterestRate = table.Column<decimal>(type: "TEXT", nullable: false),
                    OriginalPayoutAmount = table.Column<decimal>(type: "TEXT", nullable: false),
                    PayoutAmount = table.Column<decimal>(type: "TEXT", nullable: false),
                    RepaidAmount = table.Column<decimal>(type: "TEXT", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    CreatedUnixEpochSeconds = table.Column<long>(type: "INTEGER", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    DueAtUnixEpochSeconds = table.Column<long>(type: "INTEGER", nullable: true),
                    LastPaymentAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    State = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KasinoShopLoans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KasinoShopLoans_KasinoShopProfiles_BorrowerId",
                        column: x => x.BorrowerId,
                        principalTable: "KasinoShopProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KasinoShopLoans_KasinoShopProfiles_LenderId",
                        column: x => x.LenderId,
                        principalTable: "KasinoShopProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KasinoShopAssetValueChanges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AssetId = table.Column<int>(type: "INTEGER", nullable: false),
                    ValueChangeEffect = table.Column<decimal>(type: "TEXT", nullable: false),
                    ValueChangePercent = table.Column<decimal>(type: "TEXT", nullable: false),
                    Time = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    TimeUnixEpochSeconds = table.Column<long>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KasinoShopAssetValueChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KasinoShopAssetValueChanges_KasinoShopAssets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "KasinoShopAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KasinoShopInvestments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AssetId = table.Column<int>(type: "INTEGER", nullable: false),
                    InvestmentType = table.Column<int>(type: "INTEGER", nullable: false),
                    LastInterestCalculation = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    InterestRangeMin = table.Column<decimal>(type: "TEXT", nullable: false),
                    InterestRangeMax = table.Column<decimal>(type: "TEXT", nullable: false),
                    LastTaxDayCalculated = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    TaxesOwed = table.Column<decimal>(type: "TEXT", nullable: false),
                    InForeclosure = table.Column<bool>(type: "INTEGER", nullable: false),
                    InvestmentSubType = table.Column<int>(type: "INTEGER", nullable: true),
                    Extra = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KasinoShopInvestments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KasinoShopInvestments_KasinoShopAssets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "KasinoShopAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KasinoShopAssets_ProfileId",
                table: "KasinoShopAssets",
                column: "ProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_KasinoShopAssetValueChanges_AssetId",
                table: "KasinoShopAssetValueChanges",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_KasinoShopInvestments_AssetId",
                table: "KasinoShopInvestments",
                column: "AssetId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KasinoShopLoans_BorrowerId",
                table: "KasinoShopLoans",
                column: "BorrowerId");

            migrationBuilder.CreateIndex(
                name: "IX_KasinoShopLoans_LenderId",
                table: "KasinoShopLoans",
                column: "LenderId");

            migrationBuilder.CreateIndex(
                name: "IX_KasinoShopProfiles_UserId",
                table: "KasinoShopProfiles",
                column: "UserId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KasinoShopAssetValueChanges");

            migrationBuilder.DropTable(
                name: "KasinoShopInvestments");

            migrationBuilder.DropTable(
                name: "KasinoShopLoans");

            migrationBuilder.DropTable(
                name: "KasinoShopAssets");

            migrationBuilder.DropTable(
                name: "KasinoShopProfiles");
        }
    }
}
