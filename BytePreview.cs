using System;
using System.IO;
using System.Threading;

namespace SerialScope {
    // Keep a small, bounded tail of the actual bytes received, independent of the selected decoder.
    internal sealed class BytePreview {
        readonly byte[] data;
        long end;
        int length;
        public BytePreview(int capacity=131072){data=new byte[capacity];}
        public void Append(byte[] bytes,int start,int count){
            if(count==0)return;
            lock(data){
                long next=end+count;
                if(count>data.Length){start+=count-data.Length;count=data.Length;}
                int pos=(int)((next-count)%data.Length);
                int n=Math.Min(count,data.Length-pos);
                Buffer.BlockCopy(bytes,start,data,pos,n);
                if(n<count)Buffer.BlockCopy(bytes,start+n,data,0,count-n);
                length=Math.Min(data.Length,length+count);end=next;
            }
        }
        public void Clear(){lock(data){length=0;Array.Clear(data,0,data.Length);}}
        public byte[] Copy(out long offset){
            lock(data){
                offset=end-length;
                var result=new byte[length];int pos=(int)(offset%data.Length);
                int n=Math.Min(length,data.Length-pos);
                Buffer.BlockCopy(data,pos,result,0,n);
                if(n<length)Buffer.BlockCopy(data,0,result,n,length-n);
                return result;
            }
        }
        // Linear scan across block boundaries. Search never loads the entire file into memory.
        public static long Find(Stream source,byte[] needle,long start,long limit,CancellationToken token){
            if(needle.Length==0 || start>=limit)return -1;
            int[] prefix=new int[needle.Length];
            for(int i=1,j=0;i<needle.Length;i++){
                while(j>0 && needle[i]!=needle[j])j=prefix[j-1];
                if(needle[i]==needle[j])j++;
                prefix[i]=j;
            }
            source.Position=start;
            byte[] buffer=new byte[65536];int matched=0;
            while(source.Position<limit){
                token.ThrowIfCancellationRequested();
                long pos=source.Position;
                int count=source.Read(buffer,0,(int)Math.Min(limit-pos,buffer.Length));if(count==0)break;
                for(int i=0;i<count;i++){
                    byte b=buffer[i];
                    while(matched>0 && needle[matched]!=b)matched=prefix[matched-1];
                    if(needle[matched]==b)matched++;
                    if(matched==needle.Length)return pos+i+1-needle.Length;
                }
            }
            return -1;
        }
    }
}
