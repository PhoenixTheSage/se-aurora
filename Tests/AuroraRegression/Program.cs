using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ClientPlugin;
using ClientPlugin.Anomaly;
using ClientPlugin.Aurora;
using ClientPlugin.RichHud;
using ClientPlugin.Settings;
using ClientPlugin.Shaders;
using ClientPlugin.Buffers;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRageMath;
using VRageRender;

static class Program
{
 static int assertions;
 static void Check(bool value,string message){assertions++;if(!value)throw new Exception(message);}
 static void ColorTransitions()
 {
  var setter=typeof(AnomalyTerminalHook).GetMethod("SetCustomColor",BindingFlags.NonPublic|BindingFlags.Static);
  foreach(AuroraColorPreset preset in Enum.GetValues(typeof(AuroraColorPreset)))
  {
   if(preset==AuroraColorPreset.Custom)continue;
   foreach(bool bottom in new[]{true,false})
   {
    Config.Current.BottomColor=new Color(1,2,3);Config.Current.TopColor=new Color(4,5,6);Config.Current.ColorPreset=preset;
    Config.Current.GetGradientColors(out var beforeBottom,out var beforeTop);var edit=new Color(40,120,200);int saves=ConfigStorage.Saves;
    setter.Invoke(null,new object[]{bottom,edit});
    Check(Config.Current.ColorPreset==AuroraColorPreset.Custom,"Picker did not select Custom");
    Check((bottom?Config.Current.BottomColor:Config.Current.TopColor)==edit,"Edited color was lost");
    Check((bottom?Config.Current.TopColor:Config.Current.BottomColor)==new Color(bottom?beforeTop:beforeBottom),"Untouched displayed endpoint changed: "+preset);
    Check(ConfigStorage.Saves==saves+1,"Preset edit must request one deferred save");
   }
  }
  Config.Current.ColorPreset=AuroraColorPreset.Custom;var storedTop=Config.Current.TopColor;setter.Invoke(null,new object[]{true,new Color(2,7,11)});
  Check(Config.Current.TopColor==storedTop,"Existing custom endpoint changed");
 }
 // SE-Vulkan submits frames on its own thread: the callback runs inside the host's program lock
 // while the game thread runs Plugin.Update. Update must finish without waiting for that frame.
 static void GameThreadDuringOpenFrame()
 {
  int route=ClientPlugin.Backend.RendererRoute.Active;ClientPlugin.Backend.RendererRoute.Active=2;
  var plugin=new ClientPlugin.Plugin();
  Config.Current.Enabled=true;Config.Current.NightOnly=false;
  AuroraRenderer.Publish(new AuroraSnapshot(Vector3D.Zero,61500,63000,Vector3.UnitY,1,800000,1000000,60000));
  foreach(string change in new[]{"enable","recolor","disable"})
  {
   Config.Current.Enabled=change!="disable";if(change=="recolor")AuroraTextures.MarkRampDirty();
   Task update=null;bool finished=false;
   FullscreenPassRegistry.SubmitFrame(()=>
   {
    update=Task.Run(()=>plugin.Update());finished=update.Wait(3000);
    // With the old game-thread push the callback would now deadlock; skip it and report instead.
    if(finished)OwnedPassRegistry.Draw(null);
   });
   Check(finished,"Game thread waited for the open frame on "+change);
   Check(FullscreenPassRegistry.Enabled==Config.Current.Enabled,"Pass callback did not apply "+change);
   if(change=="recolor")Check(ReferenceEquals(BufferCatalog.Entries["aurora.ramp"].Rgba,AuroraTextures.Ramp.Rgba),"Pass callback did not publish the new colors");
  }
  Config.Current.Enabled=true;ClientPlugin.Backend.RendererRoute.Active=route;
 }
 sealed class LostException:Exception {public LostException(){HResult=unchecked((int)0x887A0006);}}
 static void Main()
 {
  ColorTransitions();
  Check(AnomalyScene.FrameSeconds()==0,"Pending renderer must not read DX11 clock");
  ClientPlugin.Backend.RendererRoute.Active=2;
  Check(AnomalyScene.FrameSeconds()==0,"Guest animation must wait for neutral clock");
  Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="VRage.Render11"),"Guest clock loaded DX11 renderer");
  using(var device=new Device(DriverType.Hardware,DeviceCreationFlags.None,FeatureLevel.Level_11_0))
  {
   MyRender11.DeviceInstance=device;
   var timer=Stopwatch.StartNew();bool ready=AuroraTextures.EnsureCreated(Config.Current);timer.Stop();
   Check(timer.ElapsedMilliseconds<100,"Render callback blocked on initial noise bake");
   var task=(Task<byte[]>)typeof(AuroraTextures).GetField("noisePixels",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
   Check(task.Wait(10000),"Noise worker did not finish");
   using(var sha=SHA256.Create())Check(BitConverter.ToString(sha.ComputeHash(task.Result)).Replace("-","")=="ED288ACB396B93F6445FB454DA8A009D2E0930203609F1EC61C588D3E849FF4D","Noise bytes changed");
   Check(AuroraTextures.EnsureCreated(Config.Current),"Initial texture pair did not become ready");
   var originalNoise=AuroraTextures.Noise;var originalRamp=AuroraTextures.Ramp;
   Check(AnomalyBridge.TryRegisterPack("test-pack"),"Bridge registration failed");
   Check(AnomalyBridge.VelocityDistanceScale==1000&&FullscreenPassRegistry.DistanceScale==1000,"Host decode/pack encode scale mismatch");
   Check(AnomalyBridge.PublishTextures(),"Initial catalog publication failed");int publishes=BufferCatalog.PublishCalls;
   Check(AnomalyBridge.PublishTextures()&&BufferCatalog.PublishCalls==publishes,"Unchanged textures republished");
   Check(AnomalyBridge.SetPassEnabled(true),"Pass enable failed");int enables=FullscreenPassRegistry.EnabledCalls;
   Check(AnomalyBridge.SetPassEnabled(true)&&FullscreenPassRegistry.EnabledCalls==enables,"Unchanged enabled state renotified");
   for(int i=0;i<20;i++){BufferCatalog.ResolutionChanged();Check(AuroraTextures.EnsureCreated(Config.Current),"DRS made pixels pending");Check(ReferenceEquals(originalNoise,AuroraTextures.Noise)&&ReferenceEquals(originalRamp,AuroraTextures.Ramp),"DRS recreated fixed textures");}
   Check(originalNoise.Rgba!=null&&originalRamp.Rgba!=null,"DRS retired live CPU pixels");
   GameThreadDuringOpenFrame();
   Config.Current.NightOnly=false;AuroraRenderer.Publish(new AuroraSnapshot(Vector3D.Zero,61500,63000,Vector3.UnitY,1,800000,1000000,60000));
   AuroraRenderer.PushUniforms();Check(FullscreenPassRegistry.Enabled&&FullscreenPassRegistry.Uniforms[35]==1000,"Renderer did not enable matched distance contract");
   AuroraTextures.MarkRampDirty();PublishedBuffer.UploadFailure=new InvalidOperationException("upload fixture");int errors=VRage.Utils.MyLog.Default.Errors;
   AuroraRenderer.PushUniforms();
   Check(!FullscreenPassRegistry.Enabled&&FullscreenPassRegistry.Uniforms.All(v=>v==0),"Failed setup retained enabled state/uniforms");
   Check(AuroraTextures.Ramp.Rgba!=null,"Upload failure retired the retry pixels");
   AuroraRenderer.PushUniforms();Check(VRage.Utils.MyLog.Default.Errors==errors+1,"Fault loop retried/logged again");
   PublishedBuffer.UploadFailure=null;BufferCatalog.ResolutionChanged();AuroraRenderer.PushUniforms();
   Check(FullscreenPassRegistry.Enabled&&!ReferenceEquals(originalRamp,AuroraTextures.Ramp)&&originalRamp.Rgba==null,"Recovery did not publish the replacement ramp");
   FullscreenPassRegistry.UniformFailure=new LostException();bool lost=false;
   try{AuroraRenderer.PushUniforms();}catch(LostException){lost=true;}
   Check(lost,"Genuine DXGI error was swallowed");FullscreenPassRegistry.UniformFailure=null;
   Check(RenderTraceBind.IsLostDevice(new AggregateException(new Exception("ordinary"),new LostException())),"Nested device loss not recognized");
   originalNoise=AuroraTextures.Noise;var oldRamp=AuroraTextures.Ramp;BufferCatalog.DeviceEnd();
   Check(originalNoise.Rgba==null&&oldRamp.Rgba==null&&BufferCatalog.Entries.Count==0,"Device-end publication and CPU resource cleanup failed");
   timer.Restart();Check(AuroraTextures.EnsureCreated(Config.Current),"Device recreation rebaked pixels");timer.Stop();
   Check(ReferenceEquals(task,typeof(AuroraTextures).GetField("noisePixels",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null)),"Device-end replaced CPU noise task");
   Console.WriteLine("Cached device reupload: "+timer.Elapsed.TotalMilliseconds.ToString("F3")+" ms; initial callback: "+ready);
   // A host that declines the optional contract must keep raw-metre uniforms.
   FullscreenPassRegistry.AcceptScale=false;typeof(AnomalyBridge).GetField("registered",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,false);
   Check(AnomalyBridge.TryRegisterPack("test-pack")&&AnomalyBridge.VelocityDistanceScale==1,"Older/rejecting host did not fall back to metres");
   AuroraRenderer.PushUniforms();Check(FullscreenPassRegistry.Uniforms[35]==1,"Fallback encoded kilometre alpha without host decode");
   Config.Current.Enabled=false;AuroraRenderer.PushUniforms();Check(AuroraRenderer.Status.Contains("disabled"),"Disabled setting status is missing");
   Config.Current.Enabled=true;Config.Current.NightOnly=true;AuroraRenderer.PushUniforms();Check(AuroraRenderer.Status.Contains("submitted"),"Eligible night snapshot was not submitted");
   AuroraRenderer.Publish(new AuroraSnapshot(new Vector3D(0,0,300000),61500,63000,Vector3.UnitY,1,800000,1000000,60000));
   AuroraRenderer.PushUniforms();Check(AuroraRenderer.Status.Contains("Night only")&&!FullscreenPassRegistry.Enabled,"Daylight gate status is missing");
   Config.Current.NightOnly=false;AuroraRenderer.Publish(new AuroraSnapshot(new Vector3D(0,0,2000000),61500,63000,Vector3.UnitY,1,800000,1000000,60000));
   AuroraRenderer.PushUniforms();Check(AuroraRenderer.Status.Contains("distance")&&!FullscreenPassRegistry.Enabled,"Distance gate status is missing");
   AuroraRenderer.Publish(null);AuroraRenderer.PushUniforms();Check(!FullscreenPassRegistry.Enabled&&AuroraRenderer.Status.Contains("planet"),"Session teardown left pass enabled or stale status");AnomalyBridge.ReleaseTextures();
  }
  Console.WriteLine("PASS: "+assertions+" Aurora regression assertions, runtime "+Environment.Version);
 }
}
