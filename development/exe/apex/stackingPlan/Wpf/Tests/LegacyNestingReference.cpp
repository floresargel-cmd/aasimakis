// Independent reference: original ppG.h contact-search arithmetic with Qt's
// original QPainterPath::intersects. Validation tool only; not shipped in WPF.
#include <QPainterPath>
#include <QPointF>
#include <algorithm>
#include <cmath>
#include <iomanip>
#include <iostream>
#include <vector>
#include <fstream>
static double overlap(QPainterPath p1, QPainterPath p2)
{
    double stepDist=0, maxDist=0, minDist=0, dist=0, validDist=0, oldValidDist=0;
    double maxDistance=std::max(p1.boundingRect().width(),p2.boundingRect().width());
    double step=0.5*std::min(p1.boundingRect().width(),p2.boundingRect().width());
    bool found=false; int safetyCounter=0;
    for(stepDist=-1.;stepDist<maxDistance+step+2.;stepDist+=step)
    {
        if(++safetyCounter>3)return 0.;
        if(p1.intersects(p2.translated(-stepDist,0.)))break;
        found=true;
    }
    if(!found)return 0.;
    maxDist=stepDist;minDist=stepDist-step;
    for(int i=0;i<50;i++)
    {
        dist=0.5*(maxDist+minDist);
        if(p1.intersects(p2.translated(-dist,0.)))maxDist=dist;
        else {minDist=dist;validDist=dist;if(i!=0&&std::fabs(validDist-oldValidDist)<0.1)break;oldValidDist=validDist;}
    }
    return validDist;
}
static QPainterPath path(const std::vector<QPointF>& points)
{
    QPainterPath result;
    for(size_t i=0;i<points.size();i++){result.moveTo(points[i]);result.lineTo(points[(i+1)%points.size()]);}
    return result;
}
int main(int argc, char** argv)
{
    if(argc>1)
    {
        std::ifstream input(argv[1]); if(!input)return 2;
        int die, count, checked=0; double expected,width;
        while(input>>die>>expected>>width>>count)
        {
            QPainterPath shape;
            for(int i=0;i<count;i++){double x1,y1,x2,y2;if(!(input>>x1>>y1>>x2>>y2))return 3;shape.moveTo(x1,y1);shape.lineTo(x2,y2);}
            double actual=overlap(shape,shape.translated(width,0));
            if(std::fabs(actual-expected)>0.1){std::cout<<"FAIL die "<<die<<" WPF="<<expected<<" Qt="<<actual<<"\n";return 1;}
            checked++;
        }
        std::cout<<"PASS: "<<checked<<" live DXF contact searches match Qt within 0.1 mm.\n";
        return checked>0?0:4;
    }
    auto rectangle=path({{0,0},{20,0},{20,10},{0,10}});
    auto interlock=path({{0,0},{10,0},{30,20},{20,20}});
    std::cout<<std::setprecision(17)<<"rectangle="<<overlap(rectangle,rectangle.translated(20,0))
        <<"\ninterlock="<<overlap(interlock,interlock.translated(30,0))<<"\n";
}
