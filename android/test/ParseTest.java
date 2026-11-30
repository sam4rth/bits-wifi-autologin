package io.github.sam4rth.bitsautologin;

/** Checks the portal/update parsing on a PC: see "Build it yourself" in README.md. */
public class ParseTest {
    static void check(boolean ok, String what) { if (!ok) throw new AssertionError(what); System.out.println("ok  " + what); }

    public static void main(String[] a) {
        check(Parse.tag("<requestresponse><status><![CDATA[LIVE]]></status></requestresponse>", "status").equals("LIVE"), "CDATA status");
        check(Parse.tag("<liverequestresponse><ack>ack</ack></liverequestresponse>", "ack").equals("ack"), "plain ack");
        check(Parse.tag("<x></x>", "status").isEmpty() && Parse.tag(null, "status").isEmpty(), "missing tag");
        check("Login failed. Invalid user name/password.".equals(Parse.tag("<message><![CDATA[Login failed. Invalid user name/password.]]></message>", "message")), "message");
        check("http://172.16.0.30:8090".equals(Parse.portalFrom("<form id='portal_url' action='http://172.16.0.30:8090/httpclient.html'>")), "portal from redirect");
        check("http://10.0.2.2:8099".equals(Parse.portalFrom("Location: http://10.0.2.2:8099/httpclient.html")), "10.x portal");
        check(Parse.portalFrom("http://8.8.8.8:8090/httpclient.html") == null, "public IP rejected");
        check(Parse.portalFrom("http://172.32.0.1/httpclient.html") == null, "172.32 is public");
        check(Parse.portalFrom("nothing") == null, "no portal");
        check("1.2.0".equals(Parse.releaseTag("{\"tag_name\": \"v1.2.0\", \"x\":1}")), "release tag");
        check(Parse.newer("1.2.0", "1.1.3") && !Parse.newer("1.1.3", "1.1.3") && !Parse.newer("1.1.2", "1.1.10") && Parse.newer("1.10", "1.9.9"), "version compare");
    }
}
