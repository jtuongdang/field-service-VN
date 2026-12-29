namespace FieldService.Api.Domain;

public sealed record MoneyLine(decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal? TaxRate);
public sealed record MoneyTotals(decimal[] LineAmounts, decimal Subtotal, decimal Discount, decimal Tax, decimal Total, bool TaxPending);

/// <summary>Quy tắc vnd-line-half-up/1: tiền dòng làm tròn đến đồng (nửa lên), giảm giá chung phân bổ theo tỷ trọng, thuế cộng theo từng mức thuế suất rồi làm tròn.</summary>
public static class QuoteMath
{
    public const string Rule = "vnd-line-half-up/1";
    private static decimal R(decimal d) => Math.Round(d, 0, MidpointRounding.AwayFromZero);

    public static MoneyTotals Compute(IReadOnlyList<MoneyLine> lines, decimal discount)
    {
        foreach (var l in lines)
        {
            if (l.Quantity <= 0 || l.Quantity > 1_000_000) throw DomainException.Invalid("bad_quantity", "Số lượng phải lớn hơn 0.");
            if (l.UnitPrice < 0 || l.UnitPrice > 100_000_000_000m) throw DomainException.Invalid("bad_price", "Đơn giá không hợp lệ.");
            if (l.DiscountPercent is < 0 or > 100) throw DomainException.Invalid("bad_discount", "Chiết khấu dòng phải từ 0 đến 100%.");
            if (l.TaxRate is < 0 or > 100) throw DomainException.Invalid("bad_tax", "Thuế suất không hợp lệ.");
        }
        var amounts = lines.Select(l => R(l.Quantity * l.UnitPrice * (100 - l.DiscountPercent) / 100)).ToArray();
        var subtotal = amounts.Sum();
        if (discount < 0 || discount != R(discount) || discount > subtotal) throw DomainException.Invalid("bad_discount", "Giảm giá chung phải là số đồng nguyên và không vượt tạm tính.");

        var shares = new decimal[amounts.Length];
        if (discount > 0)
        {
            var left = discount;
            var last = Array.FindLastIndex(amounts, a => a > 0);
            for (var i = 0; i < amounts.Length; i++)
            {
                shares[i] = i == last ? left : Math.Min(left, Math.Floor(discount * amounts[i] / subtotal));
                left -= shares[i];
                if (i == last) break;
            }
        }
        var tax = lines.Select((l, i) => (Rate: l.TaxRate ?? 0, Base: amounts[i] - shares[i]))
            .GroupBy(x => x.Rate).Sum(g => R(g.Sum(x => x.Base) * g.Key / 100));
        return new MoneyTotals(amounts, subtotal, discount, tax, subtotal - discount + tax, lines.Any(l => l.TaxRate == null));
    }
}
