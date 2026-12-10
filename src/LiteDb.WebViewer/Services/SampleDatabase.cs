using LiteDB;

namespace LiteDb.WebViewer.Services;

/// <summary>
/// Fills an empty database with a small, deterministic store dataset (customers, products, orders)
/// so the studio can be tried without bringing a file. All values are generated and fictitious.
/// </summary>
public static class SampleDatabase
{
    /// <summary>File name of the sample database.</summary>
    public const string FileName = "sample-store.db";

    private static readonly string[] FirstNames = ["Ana", "Bruno", "Carla", "Diego", "Elena", "Felipe", "Grace", "Hugo", "Ines", "Jonas", "Kira", "Luis", "Marta", "Nadia", "Otto", "Paula", "Rafael", "Sofia", "Tomas", "Vera"];
    private static readonly string[] LastNames = ["Almeida", "Becker", "Costa", "Dubois", "Evans", "Ferreira", "Garcia", "Hansen", "Ito", "Jensen", "Kowalski", "Lopes", "Moreau", "Nakamura", "Olsen", "Pereira", "Rossi", "Silva", "Tanaka", "Weber"];
    private static readonly string[] Cities = ["Lisbon", "Porto", "São Paulo", "Berlin", "Lyon", "Osaka", "Copenhagen", "Kraków", "Milan", "Toronto"];
    private static readonly string[] Categories = ["Books", "Garden", "Kitchen", "Music", "Outdoor", "Toys"];
    private static readonly string[] Adjectives = ["Compact", "Classic", "Folding", "Heavy-duty", "Mini", "Portable", "Smart", "Wooden"];
    private static readonly string[] Nouns = ["Lamp", "Kettle", "Chair", "Speaker", "Planter", "Notebook", "Backpack", "Puzzle", "Grill", "Tent"];
    private static readonly string[] Statuses = ["pending", "paid", "shipped", "delivered", "cancelled"];

    /// <summary>Creates the collections, documents and indexes.</summary>
    /// <param name="db">An empty database.</param>
    public static void Populate(LiteDatabase db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var random = new Random(5);
        var start = new DateTime(2025, 1, 1, 9, 0, 0, DateTimeKind.Utc);

        var customers = db.GetCollection("customers");
        var products = db.GetCollection("products");
        var orders = db.GetCollection("orders");

        var customerDocs = Enumerable.Range(1, 120).Select(i =>
        {
            var first = FirstNames[random.Next(FirstNames.Length)];
            var last = LastNames[random.Next(LastNames.Length)];
            var doc = new BsonDocument
            {
                ["_id"] = i,
                ["name"] = $"{first} {last}",
                ["email"] = $"{first}.{last}{i}@example.com".ToLowerInvariant(),
                ["active"] = random.NextDouble() > 0.15,
                ["createdAt"] = start.AddDays(random.Next(0, 600)).AddMinutes(random.Next(0, 1440)),
                ["address"] = new BsonDocument
                {
                    ["city"] = Cities[random.Next(Cities.Length)],
                    ["zip"] = random.Next(10000, 99999).ToString(),
                },
                ["tags"] = new BsonArray(Enumerable.Range(0, random.Next(0, 3)).Select(_ => new BsonValue(random.Next(2) == 0 ? "vip" : "newsletter")).Distinct()),
            };

            if (random.NextDouble() > 0.8) doc["phone"] = BsonValue.Null;

            return doc;
        }).ToList();

        customers.InsertBulk(customerDocs);

        var productDocs = Enumerable.Range(1, 40).Select(i => new BsonDocument
        {
            ["_id"] = $"P{i:000}",
            ["name"] = $"{Adjectives[random.Next(Adjectives.Length)]} {Nouns[random.Next(Nouns.Length)]}",
            ["category"] = Categories[random.Next(Categories.Length)],
            ["price"] = Math.Round((decimal)(random.NextDouble() * 180 + 5), 2),
            ["stock"] = random.Next(0, 250),
        }).ToList();

        products.InsertBulk(productDocs);

        var orderDocs = Enumerable.Range(1, 400).Select(i =>
        {
            var items = new BsonArray();
            decimal total = 0;

            foreach (var product in productDocs.OrderBy(_ => random.Next()).Take(random.Next(1, 4)))
            {
                var qty = random.Next(1, 4);
                var price = product["price"].AsDecimal;
                total += qty * price;
                items.Add(new BsonDocument { ["product"] = product["_id"], ["qty"] = qty, ["price"] = price });
            }

            return new BsonDocument
            {
                ["_id"] = ObjectId.NewObjectId(),
                ["number"] = 1000 + i,
                ["customer"] = new BsonDocument { ["$id"] = customerDocs[random.Next(customerDocs.Count)]["_id"], ["$ref"] = "customers" },
                ["date"] = start.AddDays(random.Next(0, 700)).AddMinutes(random.Next(0, 1440)),
                ["status"] = Statuses[random.Next(Statuses.Length)],
                ["items"] = items,
                ["total"] = total,
            };
        }).ToList();

        orders.InsertBulk(orderDocs);

        customers.EnsureIndex("email", unique: true);
        customers.EnsureIndex("city", "$.address.city");
        products.EnsureIndex("category");
        orders.EnsureIndex("status");
        orders.EnsureIndex("customer", "$.customer.$id");
    }

    /// <summary>Starter SQL shown in the first query tab of the sample database.</summary>
    public const string StarterSql =
        """
        -- Sample store: customers, products, orders. Press F5 or Ctrl+Enter to run.
        -- Select part of the text to run only that part.

        SELECT name, email, address.city
          FROM customers
         WHERE active = true
         ORDER BY name
         LIMIT 20;

        -- Revenue by order status:
        -- SELECT { status: @key, orders: COUNT(*), revenue: SUM(*.total) } FROM orders GROUP BY status;

        -- Orders with their customer (follows the DbRef):
        -- SELECT $ FROM orders INCLUDE customer WHERE number < 1010;
        """;
}
