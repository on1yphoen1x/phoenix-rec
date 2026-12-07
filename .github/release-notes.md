Download Ember.zip, unzip it, drag Ember into Applications and open it.

**macOS will block it the first time.** Ember is self-signed, not signed through the Apple Developer Program. To allow it once:

1. Open Ember. When the warning appears, click **Done**.
2. Go to Apple menu > **System Settings** > **Privacy & Security**.
3. Scroll to **Security** and click **Open Anyway** next to the Ember message.
4. Enter your password or use Touch ID, then click **Open Anyway** again.

On macOS 15 and later, right-click > Open no longer skips the warning. Terminal alternative: `xattr -dr com.apple.quarantine /Applications/Ember.app`

If you already have Ember, it updates itself and you don't need to do this again.
