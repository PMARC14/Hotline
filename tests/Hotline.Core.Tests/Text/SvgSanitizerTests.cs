using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text;

namespace Hotline.Core.Tests.Text;

/// <summary>The SVG allowlist: drawings and text stay, anything active or external goes.</summary>
public sealed class SvgSanitizerTests
{
    // #1 SVG sanitizer (allowlist)
    [Theory]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><script href="x.js"/><circle r="1"/></svg>""")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" onload=alert(1)><circle r="1"/></svg>""")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><a href="javascript:alert(1)"><circle r="1"/></a></svg>""")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><animate onbegin="alert(1)"/><circle r="1"/></svg>""")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><foreignObject><div>x</div></foreignObject><circle r="1"/></svg>""")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><image href="https://evil.example/t.png"/><circle r="1"/></svg>""")]
    public void Anything_active_or_external_is_removed(string svg)
    {
        var clean = SvgSanitizer.Sanitize(svg);
        if (clean is null) return; // not well-formed (e.g. unquoted onload=): rejected entirely, nothing is shown or opened
        Assert.DoesNotContain("script", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onbegin", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("foreignObject", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil.example", clean);
        Assert.Contains("<circle", clean);
    }

    [Fact]
    public void Drawings_and_text_are_kept_and_non_svg_is_rejected()
    {
        var clean = SvgSanitizer.Sanitize("""<svg viewBox="0 0 10 10"><defs><marker id="m"><path d="M0 0L1 1"/></marker></defs><text x="1" y="2" fill="#000">Area = πr²</text><line x1="0" y1="0" x2="1" y2="1" marker-end="url(#m)"/></svg>""")!;
        Assert.Contains("Area = πr²", clean);
        Assert.Contains("marker-end", clean);
        Assert.Contains("xmlns=\"http://www.w3.org/2000/svg\"", clean);
        Assert.Null(SvgSanitizer.Sanitize("<html><body/></html>"));
        Assert.Null(SvgSanitizer.Sanitize("<svg><unclosed"));
        Assert.Null(SvgSanitizer.Sanitize("""<!DOCTYPE svg [<!ENTITY x "y">]><svg>&x;</svg>"""));
    }
}
