using System.Buffers.Binary;

internal static class VideoAbsolutePathSelfTests
{
    internal static int Run()
    {
        int count=0;
        void Check(bool value){if(!value)throw new InvalidDataException("Video path contract failed");count++;}
        try
        {
            var signatures=VideoAbsolutePathCompatibility.Signatures.ToDictionary(s=>s.Rva,s=>Convert.FromHexString(s.Bytes));
            VideoAbsolutePathCompatibility.Validate((rva,size)=>signatures[rva]);
            foreach(var entry in signatures)
                for(int index=0;index<entry.Value.Length;index++)
                {
                    byte[] corrupt=entry.Value.ToArray();corrupt[index]^=1;bool rejected=false;
                    try{VideoAbsolutePathCompatibility.Validate((rva,size)=>rva==entry.Key?corrupt:signatures[rva]);}
                    catch(InvalidDataException){rejected=true;}
                    Check(rejected);
                }
            const long image=0x140000000;
            foreach(var (rva,active) in new (int,bool)[]{(0x511C33F,false),(0x511C340,true),(0x511CACA,true),(0x511CACB,false)})
            {
                byte[] stack=new byte[16];BinaryPrimitives.WriteInt64LittleEndian(stack.AsSpan(8),image+rva);
                Check(VideoAbsolutePathCompatibility.HasActiveFrame(image,image+rva,[])==active);
                Check(VideoAbsolutePathCompatibility.HasActiveFrame(image,image+1,stack)==active);
            }
            byte[] original=Convert.FromHexString(VideoAbsolutePathCompatibility.Original),patch=[0xE8,1,2,3,4,0x90];
            byte[] memory=original.ToArray();
            VideoAbsolutePathCompatibility.ApplyPatch(patch,b=>memory=b.ToArray(),()=>memory);
            Check(memory.SequenceEqual(patch));
            memory=original.ToArray();int writes=0;var failure=new IOException("partial write");Exception? observed=null;
            try{VideoAbsolutePathCompatibility.ApplyPatch(patch,b=>{writes++;if(writes==1){memory[0]=b[0];throw failure;}memory=b.ToArray();},()=>memory);}
            catch(Exception error){observed=error;}
            Check(ReferenceEquals(observed,failure)&&writes==2&&memory.SequenceEqual(original));
            memory=original.ToArray();int reads=0;
            try{VideoAbsolutePathCompatibility.ApplyPatch(patch,b=>memory=b.ToArray(),()=>++reads==2?null:memory);Check(false);}
            catch(IOException){Check(memory.SequenceEqual(original));}
            foreach(byte[] invalid in new byte[][]{[],[0xE8,1,2,3,4],[0xE8,1,2,3,4,0]})
            {
                writes=0;bool rejected=false;
                try{VideoAbsolutePathCompatibility.ApplyPatch(invalid,_=>writes++,()=>original);}
                catch(InvalidDataException){rejected=true;}
                Check(rejected&&writes==0);
            }
            Console.WriteLine($"Video path self-test: {count}/{count}; signatures, active frames and rollback; no game accessed");
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
