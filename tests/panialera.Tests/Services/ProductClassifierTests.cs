using panialera.Services;

namespace panialera.Tests.Services;

// The names follow how products are typed in the shop (brand and line in the name, size and
// pack in the description), but they are examples, not the shop's catalog.
public class ProductClassifierTests
{
    [Theory]
    [InlineData("HUGGIES SUPREME", "XG x 52", "XG", 52)]
    [InlineData("HUGG CLASSIC MEGA", "TALLES M X 68", "M", 68)]
    [InlineData("BABYSEC  PREMIUM", "RN x 20", "RN", 20)]
    [InlineData("DUFFY COTTON", "XXXG x 46", "XXXG", 46)]
    [InlineData("PAÑAL ESTRELLA MEGA", "J  JUNIOR 2 X50U", "J", 50)]
    [InlineData("BABYSEC SOFT XXG x 44", "", "XXG", 44)]
    [InlineData("PAMPERS BABY M X 72", "", "M", 72)]
    [InlineData("HUGGIES JUMBO PACK", " P X 30", "P", 30)]
    public void BabyDiapers_SizeAndPack(string name, string description, string size, int pack)
    {
        var t = ProductClassifier.Classify(name, description);

        Assert.Equal(ProductClassifier.BabyDiaper, t.Type);
        Assert.Equal(size, t.Size);
        Assert.Equal(pack, t.PackUnits);
    }

    [Theory]
    [InlineData("COMODIN ANATOMICO ADULTO", "EG x 16", "EG")]
    [InlineData("COMODIN ROPA INTERIOR DESCARTABLE", "G-XG x 16", "G-XG")]
    [InlineData("COMODIN ROPA INTERIOR DESCARTABLE", "X8 TALLE P/M", "P/M")]
    [InlineData("Comodin aposito de incontinencia EXTREMA", "extra grande", "EG")]
    [InlineData("PLENITUD ADULTO-JUVENIL", "M x 16", "M")]
    public void AdultDiapers_SizesAsWritten(string name, string description, string size)
    {
        var t = ProductClassifier.Classify(name, description);

        Assert.Equal(ProductClassifier.AdultDiaper, t.Type);
        Assert.Equal(size, t.Size);
    }

    [Theory]
    [InlineData("TOALLAS HUMEDAS BABYSEC", "X 50 UNID", "Toallitas húmedas")]
    [InlineData("TOALLA HUMEDA COMODIN ADULTOS", "X 60un", "Toallitas húmedas")]
    [InlineData("JABON LIQUIDO HUGGIES", "X 200 ML", "Higiene y cuidado")]
    [InlineData("cepillo de dientes bambu", "adulto", "Higiene y cuidado")]
    [InlineData("PA SPLASHERS POS G X11", "", "Pañal de pileta")]
    [InlineData("PROTECTOR DIARIO KOTEX", "X 60 UN", "Higiene femenina")]
    [InlineData("DONCELLA APOSITO POST PARTO", "X 10un", "Maternidad")]
    [InlineData("biker rosa talle 8", "", "Ropa")]
    [InlineData("MAMADERA BOCA ANCHA", "", "Accesorios bebé")]
    [InlineData("stiker con gemas", "", "Juguetes")]
    [InlineData("leche avant", "x 800gr", "Alimentos")]
    [InlineData("cosa rara", "", "Otro")]
    public void Types(string name, string description, string type)
    {
        Assert.Equal(type, ProductClassifier.Classify(name, description).Type);
    }

    [Fact]
    public void Category_HelpsWhenTheNameDoesNotSayIt()
    {
        Assert.Equal("Pañal de pileta", ProductClassifier.Classify("MARCA X", "G", "PAÑALES DE PILETA").Type);
    }

    [Theory]
    [InlineData("biker rosa talle 6", "", "6")]
    [InlineData("remera niño talle 4-5 años", "", "4-5")]
    [InlineData("MEDIA BEBE", "LISA TALLE 00", "00")]
    public void Clothes_TalleIsTheSize(string name, string description, string size)
    {
        Assert.Equal(size, ProductClassifier.Classify(name, description).Size);
    }

    [Theory]
    [InlineData("ALGODON ESTRELLA", "X 500GR")]
    [InlineData("SHAMPOO BABY", "SUAVE X 250 ML")]
    [InlineData("alcohol etilico", "x 1 lts")]
    public void Contents_AreNotPackUnits(string name, string description)
    {
        Assert.Null(ProductClassifier.Classify(name, description).PackUnits);
    }

    [Theory]
    [InlineData("HUGGIES FLEX COMFORT(VERDE)", "HUGGIES FLEX COMFORT")]
    [InlineData("HUGG CLASSIC AHORRO PACK ", "HUGGIES CLASSIC AHORRO PACK")]
    [InlineData("BABYSEC SOFT XXG x 44", "BABYSEC SOFT")]
    [InlineData("TOALLAS HUMEDAS marca x 120", "TOALLAS HUMEDAS MARCA")]
    [InlineData("Pañal Estrella", "PANAL ESTRELLA")]
    [InlineData("  ", "(sin nombre)")]
    public void Family_IsTheNameWithoutSizeOrPack(string name, string family)
    {
        Assert.Equal(family, ProductClassifier.Family(name));
    }

    [Fact]
    public void AllSizesOfALine_ShareTheFamily()
    {
        var families = new[] { ("DUFFY COTTON", "P x 40"), ("DUFFY COTTON ", "G x 32"), ("DUFFY  COTTON", "XXG x 26") }
            .Select(p => ProductClassifier.Classify(p.Item1, p.Item2).Family)
            .Distinct();

        Assert.Equal(["DUFFY COTTON"], families);
    }

    [Theory]
    [InlineData("RN", "Bebé chico")]
    [InlineData("M", "Bebé chico")]
    [InlineData("G", "Bebé mediano")]
    [InlineData("XG", "Bebé mediano")]
    [InlineData("XXG", "Bebé grande")]
    [InlineData("J", "Bebé grande")]
    public void BabyStage_BySize(string size, string stage)
    {
        Assert.StartsWith(stage, ProductClassifier.BabyStage(size));
    }

    [Fact]
    public void BabyStage_UnknownSize_IsNull()
    {
        Assert.Null(ProductClassifier.BabyStage("EG"));
        Assert.Null(ProductClassifier.BabyStage(null));
    }
}
