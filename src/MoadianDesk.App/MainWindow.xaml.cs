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

    private void Persons_Click(object sender, RoutedEventArgs e) =>
        new DataBrowserWindow(DataBrowserMode.Persons) { Owner = this }.ShowDialog();

    private void Invoices_Click(object sender, RoutedEventArgs e) =>
        new DataBrowserWindow(DataBrowserMode.Invoices) { Owner = this }.ShowDialog();

    private void FinancialTransactions_Click(object sender, RoutedEventArgs e) =>
        new FinancialTransactionsWindow { Owner = this }.ShowDialog();

    private void OperationalReset_Click(object sender, RoutedEventArgs e) =>
        new OperationalResetWindow { Owner = this }.ShowDialog();
}
