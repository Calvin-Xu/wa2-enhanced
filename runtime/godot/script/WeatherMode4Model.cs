// SPDX-License-Identifier: MIT
// Independently authored from measured mode-4 updates and command behavior.
using System;
using System.IO;
using System.Collections.Generic;

public sealed class WeatherRandomStream
{
    public uint State;
    public WeatherRandomStream(uint seed){State=seed;}
    public int Next(){State=unchecked(State*214013u+2531011u);return (int)((State>>16)&32767);}
}

public sealed class WeatherMode4Model
{
    public sealed class Particle
    {
        public short Active,Kind,Age;
        public float Angle,Radius,Lateral,Phase,AuxSpeed,AuxPhase,AuxZero;
    }
    public readonly record struct Draw(int Slot,int X,int Y,float Size,int Alpha);
    public Particle[] Particles { get; } = new Particle[400];
    private readonly WeatherRandomStream random;
    public uint Seed => random.State;
    public int RandomCalls { get; private set; }
    public int Tick { get; private set; }
    public int Population { get; private set; }
    public int Count { get; private set; }
    public int SpeedX { get; private set; }
    public int SpeedY { get; private set; }
    public float CurrentSpeedX { get; private set; }
    public float CurrentSpeedY { get; private set; }
    public int Turbulence { get; private set; }
    public int TargetTurbulence { get; private set; }
    private bool initialize;
    public static readonly short[] Drift=CreateDrift();
    public WeatherMode4Model(int count,uint seed,int speedY,int turbulence,bool loaded,int speedX=0,WeatherRandomStream stream=null)
    {
        Count=Math.Clamp(count,0,400);random=stream??new WeatherRandomStream(seed);SpeedY=speedY;Turbulence=turbulence;initialize=loaded;
        SpeedX=speedX;CurrentSpeedX=speedX;CurrentSpeedY=speedY;
        for(int i=0;i<400;i++)Particles[i]=new Particle();
    }
    public void SetSpeedX(int value){if(value!=-1000)SpeedX=value;}
    public void SetSpeedY(int value){if(value!=-1000)SpeedY=value;}
    public void SetCount(int value){if(value!=-1000)Count=Math.Clamp(value,0,400);}
    public void SetTurbulence(int value){if(value!=-1000)TargetTurbulence=value;}
    private static short[] CreateDrift()
    {
        var values=new short[256];
        for(int i=0;i<256;i++)values[i]=(short)(Math.Sin(i*Math.PI/128)*4096);
        return values;
    }
    private int Random()
    {
        RandomCalls++;return random.Next();
    }
    private void Birth(int slot,bool distributed,bool outer)
    {
        var p=Particles[slot];p.Active=1;p.Kind=(short)(Random()%4);
        p.Angle=(float)((Random()%360)/3.141592);
        p.Radius=Random()%(distributed?1300:100)+(outer?1300:100);
        if(distributed){p.Age=(short)(Random()%360);p.AuxPhase=Random()%360;}
        else{p.Age=0;p.AuxPhase=1;p.AuxZero=0;}
        p.Lateral=(float)((Random()%30)/10.0-1);
        if(p.Lateral>=0&&p.Lateral<0.4)p.Lateral=0.4f;
        if(p.Lateral<0&&p.Lateral>-0.4)p.Lateral=-0.4f;
        p.Phase=Random()%360;
        p.AuxSpeed=(float)((float)((Random()%(100*(4-p.Kind)))/100.0+1)*0.5);
    }
    public List<Draw> Update()
    {
        // Measured command targets approach by one per original update. The
        // turbulence path only raises its current value; it does not lower it.
        CurrentSpeedX=Math.Clamp((float)SpeedX,CurrentSpeedX-1,CurrentSpeedX+1);
        CurrentSpeedY=Math.Clamp((float)SpeedY,CurrentSpeedY-1,CurrentSpeedY+1);
        if(Turbulence<TargetTurbulence)Turbulence++;
        Tick++;
        if(initialize)
        {
            initialize=false;int initial=Count*4/5;
            for(int i=0;i<initial;i++)Birth(i,true,false);
            Population=initial;
        }
        int period=Math.Max(4,(int)(100/Math.Max(1,(float)Math.Sqrt(Count))));
        if(Population<Count&&Tick%period==0){Birth(Population,false,false);Population++;}
        var result=new List<Draw>();
        for(int i=0;i<Population;i++)
        {
            var p=Particles[i];if(p.Active==0)continue;
            p.Phase=p.Phase<360?(float)(p.Phase+0.2):0;
            p.Radius=(float)(p.Radius+(p.Radius+100.0+CurrentSpeedY)/400);
            if(p.Radius>=1400)
            {
                if(i>=Count){Population--;p.Active=0;continue;}
                Birth(i,false,true);p.Radius=100+Random()%100;
            }
            double theta=Math.Sin(p.Phase/3.141592)/(p.Radius*0.5+1)+p.Angle;
            int x0=(int)(Math.Cos(theta)*p.Radius*p.Lateral+640);
            int y0=(int)(Math.Sin(theta)*p.Radius*p.Lateral+360);
            int x=(int)(x0+p.Age*Drift[p.Age&255]/4096.0*Turbulence/100);
            int y=(int)(y0+p.Age*Drift[(p.Age+64)&255]/4096.0*Turbulence/100);
            double alpha=p.Radius<450?(p.Radius-200.0)*0.5:
                p.Radius<1300?Math.Clamp(125-(p.Radius-450.0)*0.25,32,255):32-(p.Radius-1300.0)*32/100;
            float size=(float)((5-p.Kind)*(double)p.Radius/100/Math.Abs(p.Lateral)*0.5);
            result.Add(new Draw(i,x,y,size,(int)alpha));p.Age=unchecked((short)(p.Age+1));
        }
        return result;
    }
    public byte[] ParticleBytes()
    {
        using var output=new MemoryStream();using var w=new BinaryWriter(output);
        foreach(var p in Particles)
        {
            w.Write(p.Active);w.Write(p.Kind);w.Write((short)0);w.Write((short)0);w.Write(p.Age);w.Write((short)0);
            w.Write(p.Angle);w.Write(p.Radius);w.Write(p.Lateral);w.Write(p.Phase);w.Write(p.AuxSpeed);w.Write(p.AuxPhase);w.Write(p.AuxZero);
        }
        return output.ToArray();
    }
}
