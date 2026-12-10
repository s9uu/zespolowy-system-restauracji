using System.Net;
using Microsoft.AspNetCore.Mvc;
using Restauracja.Api.Baza;
using Restauracja.Shared;
using Stripe;
using Stripe.Checkout;

namespace Restauracja.Api.Controllers;

[ApiController]
[Route("api/platnosci")]
public class PlatnosciController : ControllerBase
{
    private const string AdresWeb = "https://localhost:7291";

    private readonly RestauracjaDbContext baza;
    private readonly IConfiguration konfiguracja;

    public PlatnosciController(RestauracjaDbContext baza, IConfiguration konfiguracja)
    {
        this.baza = baza;
        this.konfiguracja = konfiguracja;
    }

    [HttpPost("{kod}")]
    public async Task<ActionResult<PlatnoscDto>> ZalozPlatnosc(string kod)
    {
        var kodWielkimi = kod.ToUpperInvariant();
        var zamowienie = baza.Zamowienia.FirstOrDefault(z => z.Kod == kodWielkimi);

        if (zamowienie == null)
            return NotFound("Nie ma takiego zamówienia.");

        if (zamowienie.Oplacone)
            return Conflict("To zamówienie jest już opłacone.");

        if (zamowienie.Kwota < 2)
            return BadRequest("Płatność online jest możliwa od 2 zł.");

        var klucz = konfiguracja["Stripe:SecretKey"];
        if (string.IsNullOrEmpty(klucz))
            return StatusCode(500, "Płatność online nie działa: brak klucza Stripe:SecretKey w User Secrets.");

        if (!klucz.StartsWith("sk_test_"))
            return StatusCode(500, "Płatność online działa tylko z testowym kluczem Stripe (sk_test_...).");

        var opcje = new SessionCreateOptions
        {
            Mode = "payment",
            ClientReferenceId = zamowienie.Kod,
            SuccessUrl = $"{AdresWeb}/status/{zamowienie.Kod}?sesja={{CHECKOUT_SESSION_ID}}",
            CancelUrl = $"{AdresWeb}/status/{zamowienie.Kod}",
            LineItems = new List<SessionLineItemOptions>
            {
                new SessionLineItemOptions
                {
                    Quantity = 1,
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = "pln",
                        UnitAmount = (long)(zamowienie.Kwota * 100),
                        ProductData = new SessionLineItemPriceDataProductDataOptions
                        {
                            Name = $"Zamówienie {zamowienie.Kod}"
                        }
                    }
                }
            }
        };

        try
        {
            var sesja = await new SessionService(new StripeClient(klucz)).CreateAsync(opcje);
            return new PlatnoscDto { Url = sesja.Url };
        }
        catch (StripeException e) when (e.HttpStatusCode == HttpStatusCode.Unauthorized)
        {
            return StatusCode(500, "Stripe nie przyjął klucza Stripe:SecretKey. Sprawdź klucz testowy w User Secrets.");
        }
        catch (StripeException)
        {
            return StatusCode(502, "Nie udało się założyć płatności w Stripe. Spróbuj ponownie za chwilę.");
        }
    }

    // woła strona statusu po powrocie ze Stripe, bez logowania bo gość też płaci
    [HttpPost("{kod}/potwierdz")]
    public async Task<IActionResult> PotwierdzPlatnosc(string kod, [FromQuery] string? sesja)
    {
        var kodWielkimi = kod.ToUpperInvariant();
        var zamowienie = baza.Zamowienia.FirstOrDefault(z => z.Kod == kodWielkimi);

        if (zamowienie == null)
            return NotFound("Nie ma takiego zamówienia.");

        // np. odświeżona strona albo kuchnia już oznaczyła
        if (zamowienie.Oplacone)
            return NoContent();

        if (string.IsNullOrWhiteSpace(sesja))
            return BadRequest("Brak numeru sesji płatności.");

        var klucz = konfiguracja["Stripe:SecretKey"];
        if (string.IsNullOrEmpty(klucz))
            return StatusCode(500, "Płatność online nie działa: brak klucza Stripe:SecretKey w User Secrets.");

        if (!klucz.StartsWith("sk_test_"))
            return StatusCode(500, "Płatność online działa tylko z testowym kluczem Stripe (sk_test_...).");

        Session platnosc;
        try
        {
            // nie wierzymy stronie, pytamy Stripe
            platnosc = await new SessionService(new StripeClient(klucz)).GetAsync(sesja);
        }
        catch (StripeException e) when (e.HttpStatusCode == HttpStatusCode.Unauthorized)
        {
            return StatusCode(500, "Stripe nie przyjął klucza Stripe:SecretKey. Sprawdź klucz testowy w User Secrets.");
        }
        catch (StripeException e) when (e.HttpStatusCode == HttpStatusCode.NotFound)
        {
            // zły numer sesji
            return Conflict("Płatność nie jest potwierdzona.");
        }
        catch (StripeException)
        {
            return StatusCode(502, "Nie udało się sprawdzić płatności w Stripe. Spróbuj ponownie za chwilę.");
        }

        // sesja musi być od tego zamówienia i na tę samą kwotę
        var zgadzaSie = platnosc.PaymentStatus == "paid"
            && platnosc.ClientReferenceId == zamowienie.Kod
            && platnosc.AmountTotal == (long)(zamowienie.Kwota * 100)
            && platnosc.Currency == "pln"
            && !platnosc.Livemode;

        if (!zgadzaSie)
            return Conflict("Płatność nie jest potwierdzona.");

        zamowienie.Oplacone = true;
        baza.SaveChanges();
        return NoContent();
    }
}
