#include <ableton/Link.hpp>
#include <cmath>
using Clock = ableton::Link;
#define API extern "C" __declspec(dllexport)
API Clock* startClock(int network) {
 try { auto c=new Clock(120); c->enable(network!=0); return c; } catch(...) {return nullptr;}
}
API void stopClock(Clock* c){ delete c; }
API int snapshot(Clock* c,int offset,double* bpm,double* beat){
 auto s=c->captureAppSessionState();
 *bpm=s.tempo();
 *beat=s.beatAtTime(c->clock().micros()+std::chrono::microseconds(offset),4);
 return (int)c->numPeers();
}
API void follow(Clock* c,int offset,double bpm,double beat){
 auto s=c->captureAppSessionState();
 auto t=c->clock().micros()+std::chrono::microseconds(offset);
 bool changed=false;
 if(std::abs(s.tempo()-bpm)>0.001){s.setTempo(bpm,t);changed=true;}
 double local=s.beatAtTime(t,4);
 double err=std::remainder(beat-local,4.);
 if(std::abs(err)*60000/bpm>12){
   s.forceBeatAtTime(local+err,t,4);
   changed=true;
 }
 if(changed)c->commitAppSessionState(s);
}

