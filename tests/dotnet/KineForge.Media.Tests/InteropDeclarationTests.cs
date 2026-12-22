// SPDX-License-Identifier: Apache-2.0
using KineForge.Media.Audio.Interop;
using Xunit;

namespace KineForge.Media.Tests;

/// <summary>Pins every COM interface IID to the value in the Windows SDK headers (10.0.26100), so a
/// typo cannot silently turn into E_NOINTERFACE at runtime.</summary>
public class InteropDeclarationTests
{
    [Theory]
    [InlineData(typeof(IMMDeviceEnumerator), "A95664D2-9614-4F35-A746-DE8DB63617E6")]   // mmdeviceapi.h
    [InlineData(typeof(IMMDeviceCollection), "0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]   // mmdeviceapi.h
    [InlineData(typeof(IMMDevice), "D666063F-1587-4E43-81F1-B948E807363F")]             // mmdeviceapi.h
    [InlineData(typeof(IMMNotificationClient), "7991EEC9-7E89-4D85-8390-6C703CEC60C0")] // mmdeviceapi.h
    [InlineData(typeof(IPropertyStore), "886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]        // propsys.h
    [InlineData(typeof(IAudioEndpointVolume), "5CDF2C82-841E-4546-9722-0CF74078229A")]  // endpointvolume.h
    [InlineData(typeof(IAudioEndpointVolumeCallback), "657804FA-D6AD-4496-8A60-352752AF4F89")]
    [InlineData(typeof(IAudioSessionManager2), "77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")] // audiopolicy.h
    [InlineData(typeof(IAudioSessionEnumerator), "E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InlineData(typeof(IAudioSessionNotification), "641DD20B-4D41-49CC-ABA3-174B9477BB08")]
    [InlineData(typeof(IAudioSessionControl2), "BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InlineData(typeof(ISimpleAudioVolume), "87CE5498-68D6-44E5-9215-6DA47EF883D8")]    // audioclient.h
    public void Interface_iid_matches_sdk(Type type, string iid) => Assert.Equal(new Guid(iid), type.GUID);

    [Fact]
    public void Activation_iids_match_interface_declarations()
    {
        Assert.Equal(typeof(IAudioEndpointVolume).GUID, CoreAudio.IID_IAudioEndpointVolume);
        Assert.Equal(typeof(IAudioSessionManager2).GUID, CoreAudio.IID_IAudioSessionManager2);
    }
}
