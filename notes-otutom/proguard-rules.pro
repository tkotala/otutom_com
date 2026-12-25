# Android komponenty z manifestu
-keep public class * extends android.app.Activity
-keep public class * extends android.app.Service
-keep public class * extends android.content.BroadcastReceiver
-keep public class * extends android.content.ContentProvider
-keep class com.otutom.notes.MainActivity { *; }
-keep class com.otutom.notes.service.NetService { *; }
-keep class com.otutom.notes.service.BootReceiver { *; }
-keep class com.otutom.notes.media.AttachmentProvider { *; }
-keep class com.otutom.notes.App { *; }

# Zachovat názvy pro čitelnější stacktrace
-keepattributes SourceFile,LineNumberTable
-renamesourcefileattribute SourceFile

# QR generování a dekódování – knihovna se nesmí odstranit ani přejmenovat
-keep class com.google.zxing.** { *; }

# ZXing volitelné části, které na Androidu nejsou
-dontwarn java.awt.**
-dontwarn javax.imageio.**
-dontwarn java.applet.**
-dontwarn com.google.zxing.**

-printmapping build/mapping.txt

# Most doplňků volá JavaScript podle názvu
-keepattributes *Annotation*
-keepclassmembers class * { @android.webkit.JavascriptInterface <methods>; }

# Shizuku: rozhraní mezi procesy a soukromá newProcess volaná podle názvu
-keep class rikka.shizuku.** { *; }
-keep class moe.shizuku.** { *; }
-dontwarn androidx.annotation.**
-dontwarn rikka.sui.**
