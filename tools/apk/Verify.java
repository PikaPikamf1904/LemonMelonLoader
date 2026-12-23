import com.android.apksig.ApkVerifier;
import java.io.File;
import java.security.MessageDigest;
import java.security.cert.X509Certificate;

public class Verify {
  public static void main(String[] a) throws Exception {
    ApkVerifier.Builder verifier = new ApkVerifier.Builder(new File(a[0]));
    // Second argument: lowest Android API level to check for, when the file does not name one (split APKs).
    if (a.length > 1) verifier.setMinCheckedPlatformVersion(Integer.parseInt(a[1]));
    ApkVerifier.Result r = verifier.build().verify();
    System.out.println("verified=" + r.isVerified());
    System.out.println("v1=" + r.isVerifiedUsingV1Scheme() + " v2=" + r.isVerifiedUsingV2Scheme() + " v3=" + r.isVerifiedUsingV3Scheme());
    for (ApkVerifier.IssueWithParams e : r.getErrors()) System.out.println("ERROR " + e);
    for (ApkVerifier.IssueWithParams w : r.getWarnings()) System.out.println("WARN " + w);
    for (X509Certificate c : r.getSignerCertificates()) {
      System.out.println("signer=" + c.getSubjectX500Principal() + " sha256=" + java.util.HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(c.getEncoded())));
    }
    System.exit(r.isVerified() ? 0 : 1);
  }
}
