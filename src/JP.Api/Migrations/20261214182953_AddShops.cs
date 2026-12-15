using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JP.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddShops : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing items already point to no shop, so the new column cannot be mandatory yet.
            // Order: table -> nullable column -> fill the data -> mandatory column + foreign key.
            migrationBuilder.CreateTable(
                name: "Shops",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Slug = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    LogoUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    BannerUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ContactPhone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Shops", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Shops_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Shops_OwnerId",
                table: "Shops",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Shops_Slug",
                table: "Shops",
                column: "Slug",
                unique: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ShopId",
                table: "Items",
                type: "uuid",
                nullable: true);

            // One active shop per user who has at least one item: name = user name, slug = the user
            // name made URL-safe (same idea as ShopSlug.FromName), suffixed -2, -3... when it is
            // already taken or reserved. Users without items get no shop: onboarding will offer one.
            // The list of reserved words is copied here on purpose: a migration must not change
            // when the application code changes.
            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    u RECORD;
                    base_slug text;
                    candidate text;
                    n int;
                BEGIN
                    FOR u IN
                        SELECT us."Id", us."UserName", us."City", us."CreatedAt"
                        FROM "AspNetUsers" us
                        WHERE EXISTS (SELECT 1 FROM "Items" i WHERE i."SellerId" = us."Id")
                        ORDER BY us."CreatedAt", us."Id"
                    LOOP
                        base_slug := trim(both '-' from regexp_replace(lower(u."UserName"), '[^a-z0-9]+', '-', 'g'));
                        base_slug := trim(both '-' from left(base_slug, 40));
                        IF length(base_slug) < 3 THEN
                            base_slug := 'boutique';
                        END IF;

                        candidate := base_slug;
                        n := 1;
                        WHILE candidate = ANY (ARRAY['admin', 'api', 'compte', 'vendre', 'catalogue',
                                                     'connexion', 'inscription', 'aide', 'slug-available'])
                              OR EXISTS (SELECT 1 FROM "Shops" WHERE "Slug" = candidate)
                        LOOP
                            n := n + 1;
                            candidate := trim(both '-' from left(base_slug, 40 - length(n::text) - 1)) || '-' || n;
                        END LOOP;

                        INSERT INTO "Shops" ("Id", "OwnerId", "Name", "Slug", "City", "Status", "CreatedAt")
                        VALUES (gen_random_uuid(), u."Id", u."UserName", candidate, u."City", 'Active', u."CreatedAt");
                    END LOOP;
                END $$;
                """);

            // Each seller owns at most one shop at this point, so the match is unambiguous
            migrationBuilder.Sql("""
                UPDATE "Items" i
                SET "ShopId" = s."Id"
                FROM "Shops" s
                WHERE s."OwnerId" = i."SellerId";
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "ShopId",
                table: "Items",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Items_ShopId",
                table: "Items",
                column: "ShopId");

            migrationBuilder.AddForeignKey(
                name: "FK_Items_Shops_ShopId",
                table: "Items",
                column: "ShopId",
                principalTable: "Shops",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Items_Shops_ShopId",
                table: "Items");

            migrationBuilder.DropTable(
                name: "Shops");

            migrationBuilder.DropIndex(
                name: "IX_Items_ShopId",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "ShopId",
                table: "Items");
        }
    }
}
