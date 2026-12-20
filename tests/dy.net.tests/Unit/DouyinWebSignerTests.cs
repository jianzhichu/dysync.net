using dy.net.utils;
using System.Net;
using Xunit;

namespace dy.net.tests.Unit;

public class DouyinWebSignerTests
{
    private const string LongUifid =
        "aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff0011";

    [Fact]
    public void SignQuery_AppendsUifidTimestampAndSignature()
    {
        var parameters = new[]
        {
            Pair("device_platform", "webapp"),
            Pair("aid", "6383"),
            Pair("aweme_id", "123")
        };

        var signed = DouyinWebSigner.SignQuery(parameters, LongUifid, timestamp: 1788848841);

        Assert.Equal(
            "device_platform=webapp&aid=6383&aweme_id=123&uifid=" + LongUifid +
            "&timestamp=1788848841&x-secsdk-web-signature=6090b6162b96aeb107b51ab69140c764",
            signed.Query);
        Assert.Equal("6090b6162b96aeb107b51ab69140c764", signed.Signature);
        Assert.Equal("1788848841", signed.Timestamp);
        Assert.Equal(LongUifid, signed.Headers["uifid"]);
        Assert.Equal(signed.Signature, signed.Headers["x-secsdk-web-signature"]);
        Assert.Equal("1788848841", signed.Headers["x-secsdk-web-expire"]);
    }

    [Fact]
    public void SignQuery_AddsVerifyFpAndFpWhenCookieHasSVWebId()
    {
        var parameters = new[]
        {
            Pair("device_platform", "webapp"),
            Pair("aid", "6383")
        };

        var signed = DouyinWebSigner.SignQuery(parameters, "UIFID 值~*-._!()'", "verify_test fp", 1788848901);

        Assert.Equal(
            "device_platform=webapp&aid=6383&verifyFp=verify_test%20fp&fp=verify_test%20fp" +
            "&uifid=UIFID%20%E5%80%BC~*-._%21%28%29%27&timestamp=1788848901" +
            "&x-secsdk-web-signature=59d251025aa6d9d8b3d143c489d261c0",
            signed.Query);
        Assert.Equal("59d251025aa6d9d8b3d143c489d261c0", signed.Signature);
    }

    [Fact]
    public void SignQuery_WorksWithEmptyParameterList()
    {
        var signed = DouyinWebSigner.SignQuery(Array.Empty<KeyValuePair<string, string>>(), "AAAA1111", timestamp: 1788848901);

        Assert.Equal(
            "uifid=AAAA1111&timestamp=1788848901&x-secsdk-web-signature=0479f3eb2297110d45bfbd96ccccb292",
            signed.Query);
    }

    [Fact]
    public void SignQuery_EncodesLikeWebPageSignatureAlgorithm()
    {
        var signed = DouyinWebSigner.SignQuery(
            new[] { Pair("k", "a b!c'd(e)f*g~h-i_j.k") }, "AAAA1111", timestamp: 1788848901);

        Assert.Equal(
            "k=a%20b%21c%27d%28e%29f*g~h-i_j.k&uifid=AAAA1111&timestamp=1788848901" +
            "&x-secsdk-web-signature=b441b36243176ad3e166815c4e51e5bb",
            signed.Query);
    }

    [Fact]
    public void SignQuery_ReturnsUnsignedQueryWhenUifidMissing()
    {
        var signed = DouyinWebSigner.SignQuery(new[] { Pair("a", "1"), Pair("b", "x y") }, "", timestamp: 1788848901);

        Assert.Equal("a=1&b=x%20y", signed.Query);
        Assert.Empty(signed.Signature);
        Assert.Empty(signed.Headers);
    }

    [Fact]
    public void IsPlaceholderKey_MatchesSignaturePlaceholdersOnly()
    {
        Assert.True(DouyinWebSigner.IsPlaceholderKey("uifid"));
        Assert.True(DouyinWebSigner.IsPlaceholderKey("verifyFp"));
        Assert.True(DouyinWebSigner.IsPlaceholderKey("fp"));
        Assert.True(DouyinWebSigner.IsPlaceholderKey("x-secsdk-web-expire"));
        Assert.True(DouyinWebSigner.IsPlaceholderKey("x-secsdk-web-signature"));
        Assert.False(DouyinWebSigner.IsPlaceholderKey("UIFID"));
        Assert.False(DouyinWebSigner.IsPlaceholderKey("cursor"));
        Assert.False(DouyinWebSigner.IsPlaceholderKey(null));
    }

    [Fact]
    public void NormalizeSecUserId_TrimsAndExtractsFromLinksOrText()
    {
        Assert.Equal("MS4wLjABAAAA_abc-1", DouyinWebSigner.NormalizeSecUserId("  MS4wLjABAAAA_abc-1 \r\n"));
        Assert.Equal("MS4wLjABAAAA_abc-1",
            DouyinWebSigner.NormalizeSecUserId("https://www.douyin.com/user/MS4wLjABAAAA_abc-1?from_tab_name=main"));
        Assert.Equal("MS4wLjABAAAA_abc-1",
            DouyinWebSigner.NormalizeSecUserId("https://www.douyin.com/?sec_uid=MS4wLjABAAAA_abc-1&x=1"));
        Assert.Equal("MS4wLjABAAAA_abc-1",
            DouyinWebSigner.NormalizeSecUserId("复制打开抖音 看看 MS4wLjABAAAA_abc-1 的主页"));
        Assert.Equal(string.Empty, DouyinWebSigner.NormalizeSecUserId("  "));
        Assert.Equal(string.Empty, DouyinWebSigner.NormalizeSecUserId(null));
    }

    [Fact]
    public void SanitizeCookieString_StripsCookiePrefixAndNewlines()
    {
        Assert.Equal("sessionid=abc; UIFID=u1", DouyinWebSigner.SanitizeCookieString("Cookie: sessionid=abc;\r\n UIFID=u1\n"));
        Assert.Equal("sessionid=abc", DouyinWebSigner.SanitizeCookieString("  cookie :  sessionid=abc  "));
        Assert.Equal("sessionid=abc; UIFID=u1", DouyinWebSigner.SanitizeCookieString("sessionid=abc\\r\\n; UIFID=u1"));
        Assert.Equal("cookie=abc", DouyinWebSigner.SanitizeCookieString("cookie=abc"));
        Assert.Equal(string.Empty, DouyinWebSigner.SanitizeCookieString(" \r\n "));
    }

    [Fact]
    public void ParseCookieMap_KeepsFirstValueAndRoundTrips()
    {
        var map = DouyinWebSigner.ParseCookieMap(" sessionid=abc; UIFID=u1; broken; =empty; sessionid=dup; whale_cut_token= ");

        Assert.Equal("abc", map["sessionid"]);
        Assert.Equal("u1", map["UIFID"]);
        Assert.Equal("", map["whale_cut_token"]);
        Assert.False(map.ContainsKey("broken"));
        Assert.False(map.ContainsKey(""));
        Assert.Equal("sessionid=abc; UIFID=u1; whale_cut_token=", DouyinWebSigner.CookieMapToString(map));
    }

    [Fact]
    public void PickUifid_UsesPriorityThenCaseInsensitiveFallback()
    {
        Assert.Equal("lower", DouyinWebSigner.PickUifid(DouyinWebSigner.ParseCookieMap("uifid=lower; UIFID_TEMP=upper")));
        Assert.Equal("upper", DouyinWebSigner.PickUifid(DouyinWebSigner.ParseCookieMap("UIFID_TEMP=upper; ttwid=x")));
        Assert.Equal("mixed", DouyinWebSigner.PickUifid(DouyinWebSigner.ParseCookieMap("UiFid=mixed")));
        Assert.Equal("", DouyinWebSigner.PickUifid(DouyinWebSigner.ParseCookieMap("ttwid=x; uifid=")));
    }

    [Fact]
    public void MergeSetCookies_RespectsOverwriteFlag()
    {
        var map = DouyinWebSigner.ParseCookieMap("ttwid=old; sessionid=abc");
        var setCookies = new[]
        {
            "ttwid=new; Path=/; HttpOnly",
            "__ac_nonce=n1; path=/",
            "empty=; path=/"
        };

        DouyinWebSigner.MergeSetCookies(map, setCookies, overwrite: false);
        Assert.Equal("old", map["ttwid"]);
        Assert.Equal("n1", map["__ac_nonce"]);

        DouyinWebSigner.MergeSetCookies(map, setCookies, overwrite: true);
        Assert.Equal("new", map["ttwid"]);
        Assert.False(map.ContainsKey("empty"));
        Assert.Equal("abc", map["sessionid"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "blocked", true)]
    [InlineData(HttpStatusCode.OK, "  blocked\n", true)]
    [InlineData(HttpStatusCode.OK, "{\"status_code\":0}", false)]
    [InlineData(HttpStatusCode.OK, "blocked_by_something", false)]
    [InlineData(HttpStatusCode.Forbidden, "<html>Blocked by ArgusSecurityPlugin Validate Error</html>", true)]
    [InlineData(HttpStatusCode.Forbidden, "forbidden", false)]
    public void IsGatewayBlocked_DetectsGatewayResponses(HttpStatusCode statusCode, string body, bool expected)
    {
        Assert.Equal(expected, DouyinWebSigner.IsGatewayBlocked(statusCode, body));
    }

    private static KeyValuePair<string, string> Pair(string key, string value) => new(key, value);
}
