internal static class SceneCompatLayoutSelfTests
{
    internal static int Run()
    {
        try
        {
            var sites=SceneCompatSites.Values;
            SceneCompatLayout.Validate(sites);
            var jade=sites.Single(site=>site.Rva==0x33EEE0F);
            if(jade.Stub!=Stubs.OriginalOnly||jade.Target!=0x5078B10||jade.Expected!="E8FC9CC801")
                throw new InvalidDataException("Native actor jade count must remain an original one-byte read");
            var selection=sites.Single(site=>site.Rva==0x33EE201);
            if(selection.Stub!=Stubs.OriginalOnly||selection.Target!=0x4FB40B0||selection.Expected!="E8AA5EBC01")
                throw new InvalidDataException("Native actor selection block must retain its original length-prefixed read");
            foreach(var (rva,target) in new[]{(0x34022A7,0x5078CC0),(0x3418486,0x5078CC0),
                (0x33EE1D7,0x4FB40B0),(0x33EE1EB,0x4FB40B0),(0x33EE1F8,0x5078CA0)})
            {
                var native=sites.Single(site=>site.Rva==rva);
                if(native.Stub.Length!=0 || native.Target!=target)
                    throw new InvalidDataException($"Native inventory/fusion reader must remain original at {rva:X}");
            }
            if(SceneCompatLayout.ActorRaw8Offset!=0x8000||SceneCompatLayout.Experience32Offset!=0x8600
                ||sites[64].Stub!=Stubs.ActorPanelRaw8||sites[67].Stub!=Stubs.Experience32
                ||sites[64].Target!=0x5078CC0||sites[67].Target!=0x5078CA0)
                throw new InvalidDataException("Actual generated scene registry differs from paired experience anchors");
            int passed=1;
            foreach(string fault in new[]{"reordered","missing","oversize","capacity","duplicate","restored-native-patch","foreign-empty","jade-count-suppressed","selection-suppressed"})
            {
                var bad=sites.ToList();
                switch(fault)
                {
                    case "reordered": (bad[64],bad[65])=(bad[65],bad[64]);break;
                    case "missing": bad.RemoveAt(67);break;
                    case "oversize": bad[0]=(bad[0].Rva,bad[0].Expected,new string('0',2*(SceneCompatLayout.SlotBytes+1)),bad[0].Target);break;
                    case "capacity": while(bad.Count<=SceneCompatLayout.AllocationBytes/SceneCompatLayout.SlotBytes)bad.Add((bad.Count,"E800000000","C3",0));break;
                    case "duplicate": bad.Add(bad[0]);break;
                    case "restored-native-patch":
                        int native=bad.FindIndex(site=>site.Rva==0x25CAD46);
                        bad[native]=(bad[native].Rva,bad[native].Expected,"C3",bad[native].Target);break;
                    case "foreign-empty": bad[0]=(bad[0].Rva,bad[0].Expected,"",bad[0].Target);break;
                    case "jade-count-suppressed":
                        int jadeCount=bad.FindIndex(site=>site.Rva==0x33EEE0F);
                        bad[jadeCount]=(bad[jadeCount].Rva,bad[jadeCount].Expected,Stubs.Absent8,bad[jadeCount].Target);break;
                    case "selection-suppressed":
                        int ability=bad.FindIndex(site=>site.Rva==0x33EE201);
                        bad[ability]=(bad[ability].Rva,bad[ability].Expected,Stubs.Absent32,bad[ability].Target);break;
                }
                bool rejected=false;
                try{SceneCompatLayout.Validate(bad);}catch(InvalidDataException){rejected=true;}
                if(!rejected)throw new InvalidDataException("Scene layout accepted "+fault);
                passed++;
            }
            Console.WriteLine($"SCENE_LAYOUT_SELF_TEST_OK {passed}/{passed}");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
