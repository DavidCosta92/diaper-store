using System.Text.Json;
using panialera.Models;
using panialera.Services;
using static panialera.Services.SaleReceipt;

namespace panialera.Tests.Services;

// The phone app's SaleReceiptTests check the same expected content: both apps must draw the same receipt.
public class SaleReceiptTests
{
    [Fact]
    public void Build_HasTitleDateItemsPricesDiscountTotalAndPayment()
    {
        var r = Build(57, new DateTime(2026, 12, 3, 15, 42, 0),
        [
            new("PAÑAL HUGGIES FLEX", "M x 68 UxB: 3 | UxD: 1", 2, 5500m),
            new("Toallitas", "", 1, 2500m),
            new("Óleo", "x 500ml", 1, 1999.5m)
        ], discount: 500m, PaymentType.MercadoPago);

        Assert.Equal("Cariñitos - Comprobante de compra", r.Title);
        Assert.Equal("Venta #57", r.Sale);
        Assert.Equal("03/12/2026 15:42", r.Date);
        Assert.Equal(
        [
            new ItemRow("2x PAÑAL HUGGIES FLEX – M x 68", "2 x $5.500", "$11.000"),
            new ItemRow("Toallitas", null, "$2.500"),
            new ItemRow("Óleo – x 500ml", null, "$1.999,50")
        ], r.Items);
        Assert.Equal(
        [
            new TotalRow("Subtotal", "$15.499,50"),
            new TotalRow("Descuento", "-$500"),
            new TotalRow("Total", "$14.999,50", Strong: true),
            new TotalRow("Pago", "Mercado Pago")
        ], r.Totals);
        Assert.Equal("¡Gracias por tu compra!", r.Thanks);
        Assert.Equal("Comprobante no válido como factura.", r.Note);
        Assert.Equal("comprobante-venta-57.png", r.FileName);
    }

    [Fact]
    public void Build_WithoutDiscount_GoesStraightToTheTotal()
    {
        var r = Build(8, new DateTime(2026, 1, 5, 9, 5, 0),
            [new("Pañal", null, 1, 5500m)], discount: 0m, PaymentType.Cash);

        Assert.Equal("05/01/2026 09:05", r.Date);
        Assert.Equal([new ItemRow("Pañal", null, "$5.500")], r.Items);
        Assert.Equal([new TotalRow("Total", "$5.500", Strong: true), new TotalRow("Pago", "Efectivo")], r.Totals);
    }

    [Fact]
    public void Build_OfASale_NeverNamesTheCustomerTheSellerOrTheDiscountReason()
    {
        var sale = new Sale
        {
            Id = 12,
            Date = new DateTime(2026, 12, 3, 10, 0, 0),
            Customer = new Customer { Name = "Marta Privada" },
            User = new User { Name = "juana" },
            DiscountAmount = 100m,
            DiscountReason = "es la vecina",
            Items = [new SaleItem { ProductName = "Pañal", ProductDescription = "G", Quantity = 1, SalePrice = 1000m, PaymentType = PaymentType.MercadoPago }]
        };

        var r = Build(sale);
        var all = JsonSerializer.Serialize(r);

        Assert.DoesNotContain("Marta", all);
        Assert.DoesNotContain("juana", all);
        Assert.DoesNotContain("vecina", all);
        Assert.Equal([new ItemRow("Pañal – G", null, "$1.000")], r.Items);
        Assert.Contains(new TotalRow("Total", "$900", Strong: true), r.Totals);
        Assert.Contains(new TotalRow("Pago", "Mercado Pago"), r.Totals);
    }
}
