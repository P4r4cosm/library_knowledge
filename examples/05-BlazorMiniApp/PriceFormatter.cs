namespace BlazorMiniApp;

public interface IPriceFormatter
{
    string Format(decimal amount);
}

public sealed class RubPriceFormatter : IPriceFormatter
{
    public string Format(decimal amount) => $"{amount:0.##} ₽";
}
