using System.Windows;
using MoadianDesk.Core.Entities;

namespace MoadianDesk.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void PurchaseImport_Click(object sender, RoutedEventArgs e) =>
        new ImportWindow(ImportDirection.Purchase) { Owner = this }.ShowDialog();

    private void SalesImport_Click(object sender, RoutedEventArgs e) =>
        new ImportWindow(ImportDirection.Sales) { Owner = this }.ShowDialog();

    private void Suppliers_Click(object sender, RoutedEventArgs e) =>
        new DataBrowserWindow(DataBrowserMode.Suppliers) { Owner = this }.ShowDialog();

    private void Customers_Click(object sender, RoutedEventArgs e) =>
        new DataBrowserWindow(DataBrowserMode.Customers) { Owner = this }.ShowDialog();

    private void PurchaseInvoices_Click(object sender, RoutedEventArgs e) =>
        new DataBrowserWindow(DataBrowserMode.PurchaseInvoices) { Owner = this }.ShowDialog();

    private void SalesInvoices_Click(object sender, RoutedEventArgs e) =>
        new DataBrowserWindow(DataBrowserMode.SalesInvoices) { Owner = this }.ShowDialog();

    private void Payments_Click(object sender, RoutedEventArgs e) =>
        new FinancialTransactionsWindow(FinancialTransactionDirection.Payment) { Owner = this }.ShowDialog();

    private void Receipts_Click(object sender, RoutedEventArgs e) =>
        new FinancialTransactionsWindow(FinancialTransactionDirection.Receipt) { Owner = this }.ShowDialog();

    private void OperationalReset_Click(object sender, RoutedEventArgs e) =>
        new OperationalResetWindow { Owner = this }.ShowDialog();
}
