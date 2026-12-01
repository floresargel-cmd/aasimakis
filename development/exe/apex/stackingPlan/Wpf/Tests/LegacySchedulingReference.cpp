// Independent arithmetic reference for the original bs.cpp weight budget and
// bst.cpp full-layer/remainder loops. Geometry is the Qt-verified 20x10 fixture.
#include <algorithm>
#include <cmath>
#include <iostream>
#include <vector>
struct Layer { double width=0; int count=0; };
struct Basket { std::vector<Layer> layers; int count=0; };
static double weight(const Basket& b,double unit)
{
    int populated=0;for(const auto& layer:b.layers)if(layer.count>0)populated++;
    return b.count*unit+populated*5.2; // two saved spacers, 2.6 kg each
}
static int addLayer(Layer& layer,int requested)
{
    int added=0;
    for(int i=0;i<requested;i++)
    {
        if(layer.width+20>100)break;
        double offset=layer.count>0?-0.0234375:0; // native Qt contact result
        layer.width+=20-offset;layer.count++;added++;
    }
    return added;
}
static int add(Basket& basket,int requested,double unit)
{
    double total=weight(basket,unit);
    if(unit+total>100)return 0;
    if(basket.layers.empty())basket.layers.push_back(Layer{});
    int allowed=std::min(requested,std::max(0,int((100-total-5.2)/unit)));
    int placed=addLayer(basket.layers.back(),allowed);
    if(placed<=0){basket.layers.push_back(Layer{});placed=addLayer(basket.layers.back(),allowed);}
    basket.count+=placed;return placed;
}
struct Result { int planned=0,baskets=0;double firstWeight=0; };
static Result schedule(int target,int multiplier,double unit,int maxBaskets=20)
{
    std::vector<Basket> baskets(1);int nominal=5*multiplier,actual=nominal,remaining=target;Result result;bool blocked=false;
    while(remaining>=nominal)
    {
        int added=add(baskets.back(),actual,unit);
        if(added>0&&added<actual)actual=added;
        if(added<=0)
        {
            if(int(baskets.size())>=maxBaskets){blocked=true;break;}
            baskets.push_back(Basket{});added=add(baskets.back(),actual,unit);
            if(added<=0){blocked=true;break;}
        }
        result.planned+=added*multiplier;remaining=target-result.planned;
    }
    if(remaining>0&&!blocked)
    {
        int request=int(std::ceil(double(remaining)/multiplier));int added=add(baskets.back(),request,unit);
        if(added<=0&&int(baskets.size())<maxBaskets){baskets.push_back(Basket{});added=add(baskets.back(),request,unit);}
        if(added>0)result.planned+=added*multiplier;
    }
    for(const auto& basket:baskets)if(basket.count>0)result.baskets++;
    result.firstWeight=weight(baskets.front(),unit);return result;
}
int main()
{
    auto five=schedule(5,1,15);auto ten=schedule(10,1,15);auto cap=schedule(10,1,15,1);auto doubled=schedule(6,2,30);
    if(five.planned!=5||five.baskets!=1||std::fabs(five.firstWeight-85.4)>1e-8)return 1;
    if(ten.planned!=9||ten.baskets!=2)return 2;
    if(cap.planned!=5||cap.baskets!=1)return 3;
    if(doubled.planned!=6||std::fabs(doubled.firstWeight-95.2)>1e-8)return 4;
    std::cout<<"PASS: native legacy weight reservation, spacer accounting, double length, basket limit and partial-remainder fixtures.\n";
}
