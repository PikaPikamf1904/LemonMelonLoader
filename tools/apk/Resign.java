import com.android.apksig.ApkSigner;
import java.io.File;
import java.io.FileInputStream;
import java.security.KeyStore;
import java.security.PrivateKey;
import java.security.cert.X509Certificate;
import java.util.List;

/** Resign IN.apk OUT.apk KEYSTORE.p12: signs a test APK with a local throwaway key (alias "test", password "android"). */
public class Resign {
  public static void main(String[] a) throws Exception {
    KeyStore store = KeyStore.getInstance("PKCS12");
    char[] password = "android".toCharArray();
    try (FileInputStream in = new FileInputStream(a[2])) { store.load(in, password); }
    var signer = new ApkSigner.SignerConfig.Builder("test", (PrivateKey) store.getKey("test", password),
        List.of((X509Certificate) store.getCertificate("test"))).build();
    new ApkSigner.Builder(List.of(signer)).setInputApk(new File(a[0])).setOutputApk(new File(a[1]))
        .setAlignmentPreserved(true).setV1SigningEnabled(false).setV2SigningEnabled(true).setV3SigningEnabled(false).build().sign();
  }
}
