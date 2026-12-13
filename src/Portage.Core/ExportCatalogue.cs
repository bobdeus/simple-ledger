namespace Portage.Core;

public enum ExportGroup { Lists, Transactions }

/// <param name="Name">qbXML type name: the request is <c>&lt;{Name}QueryRq&gt;</c>.</param>
/// <param name="Body">Request body after any <c>&lt;MaxReturned&gt;</c> element.</param>
public sealed record ExportType(
    string Name, ExportGroup Group, string Label, string Description, string Body, bool UsesIterator);

/// <summary>Everything the export can read, in export order, with the request body for each type.</summary>
public static class ExportCatalogue
{
    private const string ActiveAll = "<ActiveStatus>All</ActiveStatus>";
    private const string Custom = "<OwnerID>0</OwnerID>"; // include custom fields
    private const string Lines = "<IncludeLineItems>true</IncludeLineItems>";
    private const string LinesAndLinks = "<IncludeLineItems>true</IncludeLineItems><IncludeLinkedTxns>true</IncludeLinkedTxns>" + Custom;

    public static IReadOnlyList<ExportType> Types { get; } = Build();

    private static ExportType[] Build()
    {
        static ExportType L(string name, string label, string description, string body, bool iterator) =>
            new(name, ExportGroup.Lists, label, description, body, iterator);
        static ExportType T(string name, string label, string description, string body) =>
            new(name, ExportGroup.Transactions, label, description, body, true);

        return
        [
            L("Company", "Company information", "Your company's name, address and settings.", "", false),
            L("Account", "Chart of accounts", "Every account: bank, credit card, income, expense and so on.", ActiveAll + Custom, false),
            L("Class", "Classes", "The classes used to group income and spending.", ActiveAll, false),
            L("StandardTerms", "Payment terms", "Terms such as \"Net 30\" or \"Due on receipt\".", ActiveAll, false),
            L("PaymentMethod", "Payment methods", "Cash, check, credit card and the other ways you get paid.", ActiveAll, false),
            L("SalesTaxCode", "Sales tax codes", "The taxable and non-taxable codes.", ActiveAll, false),
            L("SalesRep", "Sales reps", "People who are credited with sales.", ActiveAll, false),
            L("Customer", "Customers", "Customers and jobs, with contact details and balances.", ActiveAll + Custom, true),
            L("Vendor", "Vendors", "Everyone you buy from or pay bills to, with contact details.", ActiveAll + Custom, true),
            L("Employee", "Employees", "Employee names and contact details.", ActiveAll + Custom, true),
            L("OtherName", "Other names", "People and companies you pay who are not vendors, customers or employees.", ActiveAll + Custom, true),
            L("Item", "Products and services", "The items you sell or buy.", ActiveAll + Custom, true),

            T("Invoice", "Invoices", "Bills you sent to customers.", LinesAndLinks),
            T("CreditMemo", "Credit memos", "Credits given to customers.", LinesAndLinks),
            T("Estimate", "Estimates", "Quotes given to customers.", LinesAndLinks),
            T("SalesOrder", "Sales orders", "Orders taken from customers.", LinesAndLinks),
            T("PurchaseOrder", "Purchase orders", "Orders placed with vendors.", LinesAndLinks),
            T("Bill", "Bills", "Bills received from vendors.", LinesAndLinks),
            T("VendorCredit", "Vendor credits", "Credits received from vendors.", LinesAndLinks),
            T("ItemReceipt", "Item receipts", "Goods received from vendors.", LinesAndLinks),
            T("SalesReceipt", "Sales receipts", "Sales paid for on the spot.", Lines + Custom),
            T("JournalEntry", "Journal entries", "Manual adjustments between accounts.", Lines + Custom),
            T("ReceivePayment", "Customer payments", "Payments received from customers.", Lines),
            T("BillPaymentCheck", "Bill payments by check", "Bills paid by check.", Lines),
            T("BillPaymentCreditCard", "Bill payments by credit card", "Bills paid by credit card.", Lines),
            T("Check", "Checks", "Checks written and other money paid out of the bank.", Lines),
            T("CreditCardCharge", "Credit card charges", "Purchases made on credit cards.", Lines),
            T("CreditCardCredit", "Credit card credits / refunds", "Refunds and credits put back on credit cards.", Lines),
            T("Deposit", "Deposits", "Money paid into the bank.", Lines),
            T("InventoryAdjustment", "Inventory adjustments", "Changes to stock quantities or values.", Lines),
            T("SalesTaxPaymentCheck", "Sales tax payments", "Sales tax paid to the tax agency.", Lines),
            T("Transfer", "Transfers", "Money moved between your own accounts.", ""),
            T("Charge", "Statement charges", "Charges added to customer statements.", ""),
            T("TimeTracking", "Time tracking", "Hours recorded against customers and jobs.", ""),
        ];
    }
}
