using System.Text.RegularExpressions;
using Billing.Core;
using Microsoft.Data.Sqlite;

namespace Billing.Data;

public sealed record Company(
    string Name, string Tagline = "", string Address = "", string StateCode = "33", string Phone = "", string Email = "", string Gstin = "",
    string BankName = "", string BankAccount = "", string BankIfsc = "", string Terms = "")
{
    internal Company Checked()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new BillingException("Enter the company name.");
        Validation.RequireState(StateCode);
        return this with
        {
            Name = Name.Trim(), Tagline = Tagline.Trim(), Address = Address.Trim(), Phone = Phone.Trim(), Email = Validation.Email(Email),
            Gstin = Validation.Gstin(Gstin, StateCode), BankName = BankName.Trim(), BankAccount = BankAccount.Trim(),
            BankIfsc = BankIfsc.Trim().ToUpperInvariant(), Terms = Terms.Trim(),
        };
    }
}

public sealed record Customer(
    string Name, string Gstin = "", string Phone = "", string Email = "", string Address = "", string StateCode = "33", string Notes = "",
    bool Active = true, long Id = 0);

public enum ItemKind { Service, Goods }

public sealed record Item(
    string Name, ItemKind Kind, string Unit, decimal Rate, decimal GstRate, string HsnSac = "", long? CategoryId = null, string Notes = "",
    bool Active = true, long Id = 0);

public sealed record Category(string Name, long Id = 0);

internal static partial class Validation
{
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex EmailPattern();

    public static string Email(string value)
    {
        var email = value.Trim();
        return email.Length == 0 || EmailPattern().IsMatch(email) ? email : throw new BillingException("Enter a valid email address.");
    }

    public static void RequireState(string code)
    {
        if (!Gst.States.ContainsKey(code)) throw new BillingException("Choose a state.");
    }

    public static string Gstin(string value, string state)
    {
        var gstin = Gst.NormaliseGstin(value);
        if (gstin.Length == 0) return "";
        if (Gst.CheckGstin(gstin) is { } problem) throw new BillingException(problem);
        return gstin[..2] == state ? gstin
            : throw new BillingException($"This GSTIN is for {Gst.States[gstin[..2]]}, but the state chosen is {Gst.States[state]}.");
    }

    public static string Phone(string value)
    {
        var phone = value.Trim();
        var valid = phone.Length == 0 || (phone.Count(char.IsAsciiDigit) is >= 8 and <= 13 && phone.All(x => char.IsAsciiDigit(x) || " +-()".Contains(x)));
        return valid ? phone : throw new BillingException("Enter a valid phone number.");
    }

    public static string HsnSac(string value)
    {
        var code = value.Trim();
        return code.Length == 0 || Gst.IsHsnOrSac(code) ? code : throw new BillingException("An HSN or SAC code has 4, 6 or 8 digits.");
    }
}

public sealed class CompanyStore(Database db)
{
    public Company Get()
    {
        using var connection = db.Open();
        return Read(connection);
    }

    public void Save(Session session, Company company)
    {
        session.Require(Permission.Administer);
        var details = company.Checked();
        db.Write(connection =>
        {
            Save(connection, details);
            db.Audit(connection, session, "company changed", details.Name);
        });
    }

    /// <summary>The number format and the next number that would be given to an invoice dated today.</summary>
    public (NumberFormat Format, long Next) Numbering()
    {
        using var connection = db.Open();
        var format = ReadFormat(connection);
        return (format, LastUsed(connection, format, db.Today) + 1);
    }

    /// <summary>Sets how invoice numbers look and the next number to use. Numbers already used cannot be reached again.</summary>
    public void SetNumbering(Session session, NumberFormat format, long nextNumber)
    {
        session.Require(Permission.Administer);
        if (nextNumber < 1) throw new BillingException("The next invoice number must be 1 or more.");
        var clean = format with { Prefix = format.Prefix.Trim().Trim('/', '-').ToUpperInvariant() };
        if (clean.Digits is < 1 or > 8) throw new BillingException("Use 1 to 8 digits.");
        var example = clean.Format(db.Today, nextNumber);
        db.Write(connection =>
        {
            var used = HighestIssued(connection, clean, db.Today);
            if (nextNumber <= used)
                throw new BillingException($"{clean.Format(db.Today, used)} has already been used. The next number must be {used + 1} or more.");
            Set(connection, "number.prefix", clean.Prefix);
            Set(connection, "number.year", clean.IncludeYear ? "1" : "0");
            Set(connection, "number.digits", clean.Digits.ToString());
            SaveLastUsed(connection, clean.SeriesFor(db.Today), nextNumber - 1);
            db.Audit(connection, session, "numbering changed", example);
        });
    }

    internal static NumberFormat ReadFormat(SqliteConnection connection)
    {
        string? Value(string key) => connection.Scalar<string>("SELECT value FROM settings WHERE key = $key", ("$key", key));
        return new NumberFormat(Value("number.prefix") ?? "INV", Value("number.year") == "1", int.Parse(Value("number.digits") ?? "2"));
    }

    internal static long LastUsed(SqliteConnection connection, NumberFormat format, DateOnly date) =>
        Math.Max(connection.Scalar<long>("SELECT last_number FROM number_series WHERE series = $series", ("$series", format.SeriesFor(date))),
            HighestIssued(connection, format, date));

    internal static void SaveLastUsed(SqliteConnection connection, string series, long number) =>
        connection.Execute("INSERT INTO number_series VALUES ($series, $last) ON CONFLICT (series) DO UPDATE SET last_number = $last",
            ("$series", series), ("$last", number));

    private static long HighestIssued(SqliteConnection connection, NumberFormat format, DateOnly date) =>
        connection.Query(@"SELECT number FROM invoices WHERE number LIKE $series ESCAPE '\'", x => format.CounterOf(date, x.Text("number")) ?? 0,
            ("$series", SqliteExtensions.LikePattern(format.SeriesFor(date))[1..])).DefaultIfEmpty(0).Max();

    internal static Company Read(SqliteConnection connection) => connection.Query("SELECT * FROM company", x => new Company(
        x.Text("name"), x.Text("tagline"), x.Text("address"), x.Text("state_code"), x.Text("phone"), x.Text("email"), x.Text("gstin"),
        x.Text("bank_name"), x.Text("bank_account"), x.Text("bank_ifsc"), x.Text("terms"))).Single();

    internal static void Save(SqliteConnection connection, Company x) => connection.Execute("""
        INSERT INTO company VALUES (1, $name, $tagline, $address, $state, $phone, $email, $gstin, $bank, $account, $ifsc, $terms)
        ON CONFLICT (id) DO UPDATE SET name = $name, tagline = $tagline, address = $address, state_code = $state, phone = $phone, email = $email,
          gstin = $gstin, bank_name = $bank, bank_account = $account, bank_ifsc = $ifsc, terms = $terms
        """, ("$name", x.Name), ("$tagline", x.Tagline), ("$address", x.Address), ("$state", x.StateCode), ("$phone", x.Phone), ("$email", x.Email),
        ("$gstin", x.Gstin), ("$bank", x.BankName), ("$account", x.BankAccount), ("$ifsc", x.BankIfsc), ("$terms", x.Terms));

    private static void Set(SqliteConnection connection, string key, string value) =>
        connection.Execute("INSERT INTO settings VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = $value", ("$key", key), ("$value", value));
}

public sealed class Customers(Database db)
{
    public Customer Save(Session session, Customer customer)
    {
        session.Require(Permission.ManageCatalogue);
        if (string.IsNullOrWhiteSpace(customer.Name)) throw new BillingException("Enter the customer name.");
        Validation.RequireState(customer.StateCode);
        var x = customer with
        {
            Name = customer.Name.Trim(), Gstin = Validation.Gstin(customer.Gstin, customer.StateCode), Phone = Validation.Phone(customer.Phone),
            Email = Validation.Email(customer.Email), Address = customer.Address.Trim(), Notes = customer.Notes.Trim(),
        };
        return db.Write(connection =>
        {
            if (x.Gstin.Length > 0 && connection.Scalar<string>("SELECT name FROM customers WHERE gstin = $gstin AND id <> $id", ("$gstin", x.Gstin), ("$id", x.Id)) is { } other)
                throw new BillingException($"{other} already has this GSTIN.");
            (string, object?)[] values =
            [
                ("$id", x.Id), ("$name", x.Name), ("$gstin", x.Gstin), ("$phone", x.Phone), ("$email", x.Email), ("$address", x.Address),
                ("$state", x.StateCode), ("$notes", x.Notes), ("$active", x.Active), ("$now", db.Now),
            ];
            var id = x.Id;
            if (id == 0)
                id = connection.Insert("""
                    INSERT INTO customers (name, gstin, phone, email, address, state_code, notes, active, created_at)
                    VALUES ($name, $gstin, $phone, $email, $address, $state, $notes, $active, $now)
                    """, values);
            else if (connection.Execute("""
                    UPDATE customers SET name = $name, gstin = $gstin, phone = $phone, email = $email, address = $address, state_code = $state,
                      notes = $notes, active = $active WHERE id = $id
                    """, values) == 0)
                throw new BillingException("This customer no longer exists.");
            db.Audit(connection, session, x.Id == 0 ? "customer added" : "customer changed", x.Name);
            return x with { Id = id };
        });
    }

    /// <summary>Deletes a customer who has no invoices. Others can only be made inactive.</summary>
    public void Delete(Session session, long id)
    {
        session.Require(Permission.ManageCatalogue);
        db.Write(connection =>
        {
            if (connection.Scalar<long>("SELECT count(*) FROM invoices WHERE customer_id = $id", ("$id", id)) > 0)
                throw new BillingException("This customer has invoices and cannot be deleted. Make the customer inactive instead.");
            var name = Find(connection, id)?.Name ?? throw new BillingException("This customer no longer exists.");
            connection.Execute("DELETE FROM customers WHERE id = $id", ("$id", id));
            db.Audit(connection, session, "customer deleted", name);
        });
    }

    public List<Customer> Search(Session session, string text = "", bool includeInactive = false, int limit = 200)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return connection.Query("""
            SELECT * FROM customers WHERE (active = 1 OR $all)
              AND (name LIKE $text ESCAPE '\' OR phone LIKE $text ESCAPE '\' OR email LIKE $text ESCAPE '\' OR gstin LIKE $text ESCAPE '\' OR address LIKE $text ESCAPE '\')
            ORDER BY name COLLATE NOCASE LIMIT $limit
            """, Map, ("$all", includeInactive), ("$text", SqliteExtensions.LikePattern(text)), ("$limit", limit));
    }

    internal static Customer? Find(SqliteConnection connection, long id) =>
        connection.Query("SELECT * FROM customers WHERE id = $id", Map, ("$id", id)).SingleOrDefault();

    private static Customer Map(SqliteDataReader x) => new(x.Text("name"), x.Text("gstin"), x.Text("phone"), x.Text("email"), x.Text("address"),
        x.Text("state_code"), x.Text("notes"), x.Flag("active"), x.Number("id"));
}

public sealed class Catalogue(Database db)
{
    public Item Save(Session session, Item item)
    {
        session.Require(Permission.ManageCatalogue);
        if (string.IsNullOrWhiteSpace(item.Name)) throw new BillingException("Enter a name for the item.");
        if (string.IsNullOrWhiteSpace(item.Unit)) throw new BillingException("Choose a unit, such as piece or kg.");
        if (item.Rate < 0) throw new BillingException("The rate cannot be negative.");
        if (item.GstRate is < 0 or > 100) throw new BillingException("GST must be between 0% and 100%.");
        var x = item with { Name = item.Name.Trim(), Unit = item.Unit.Trim(), HsnSac = Validation.HsnSac(item.HsnSac), Notes = item.Notes.Trim() };
        return db.Write(connection =>
        {
            if (connection.Scalar<long>("SELECT count(*) FROM items WHERE name = $name AND id <> $id", ("$name", x.Name), ("$id", x.Id)) > 0)
                throw new BillingException($"{x.Name} already exists.");
            (string, object?)[] values =
            [
                ("$id", x.Id), ("$name", x.Name), ("$kind", x.Kind), ("$category", x.CategoryId), ("$hsn", x.HsnSac), ("$unit", x.Unit),
                ("$rate", Money.ToPaise(x.Rate)), ("$gst", Money.ToScaled(x.GstRate, 100, "GST")), ("$notes", x.Notes), ("$active", x.Active), ("$now", db.Now),
            ];
            var id = x.Id;
            if (id == 0)
                id = connection.Insert("""
                    INSERT INTO items (name, kind, category_id, hsn_sac, unit, rate_paise, gst_bp, notes, active, created_at)
                    VALUES ($name, $kind, $category, $hsn, $unit, $rate, $gst, $notes, $active, $now)
                    """, values);
            else if (connection.Execute("""
                    UPDATE items SET name = $name, kind = $kind, category_id = $category, hsn_sac = $hsn, unit = $unit, rate_paise = $rate,
                      gst_bp = $gst, notes = $notes, active = $active WHERE id = $id
                    """, values) == 0)
                throw new BillingException("This item no longer exists.");
            db.Audit(connection, session, x.Id == 0 ? "item added" : "item changed", x.Name);
            return x with { Id = id };
        });
    }

    /// <summary>Deleting is safe: saved invoices keep their own copy of the name, description, price and tax.</summary>
    public void Delete(Session session, long id)
    {
        session.Require(Permission.ManageCatalogue);
        db.Write(connection =>
        {
            var name = connection.Scalar<string>("SELECT name FROM items WHERE id = $id", ("$id", id)) ?? throw new BillingException("This item no longer exists.");
            connection.Execute("DELETE FROM items WHERE id = $id", ("$id", id));
            db.Audit(connection, session, "item deleted", name);
        });
    }

    public List<Item> Search(Session session, string text = "", long? category = null, bool includeInactive = false, int limit = 200)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return connection.Query("""
            SELECT * FROM items WHERE (active = 1 OR $all) AND ($category IS NULL OR category_id = $category)
              AND (name LIKE $text ESCAPE '\' OR hsn_sac LIKE $text ESCAPE '\' OR notes LIKE $text ESCAPE '\')
            ORDER BY name LIMIT $limit
            """, x => new Item(x.Text("name"), x.Choice<ItemKind>("kind"), x.Text("unit"), x.Hundredths("rate_paise"), x.Hundredths("gst_bp"),
                x.Text("hsn_sac"), x.NumberOrNull("category_id"), x.Text("notes"), x.Flag("active"), x.Number("id")),
            ("$all", includeInactive), ("$category", category), ("$text", SqliteExtensions.LikePattern(text)), ("$limit", limit));
    }

    public Category SaveCategory(Session session, Category category)
    {
        session.Require(Permission.ManageCatalogue);
        var name = category.Name.Trim();
        if (name.Length == 0) throw new BillingException("Enter a category name.");
        return db.Write(connection =>
        {
            if (connection.Scalar<long>("SELECT count(*) FROM categories WHERE name = $name AND id <> $id", ("$name", name), ("$id", category.Id)) > 0)
                throw new BillingException($"{name} already exists.");
            var id = category.Id;
            if (id == 0) id = connection.Insert("INSERT INTO categories (name) VALUES ($name)", ("$name", name));
            else connection.Execute("UPDATE categories SET name = $name WHERE id = $id", ("$name", name), ("$id", id));
            return new Category(name, id);
        });
    }

    /// <summary>Removes the category. Its items stay and become uncategorised.</summary>
    public void DeleteCategory(Session session, long id)
    {
        session.Require(Permission.ManageCatalogue);
        db.Write(connection => { connection.Execute("DELETE FROM categories WHERE id = $id", ("$id", id)); });
    }

    public List<Category> Categories(Session session)
    {
        session.Require(Permission.ViewRecords);
        using var connection = db.Open();
        return connection.Query("SELECT * FROM categories ORDER BY name", x => new Category(x.Text("name"), x.Number("id")));
    }
}
