package com.razeltech.mototalkie;
import android.os.Bundle;
import com.getcapacitor.BridgeActivity;

public class MainActivity extends BridgeActivity {
  @Override public void onCreate(Bundle s) {
    registerPlugin(RidePlugin.class);
    super.onCreate(s);
  }
}
