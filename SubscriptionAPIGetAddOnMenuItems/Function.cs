using Amazon.Lambda.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScanPay.DataModel.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.GetAddOnMenuItems
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "GetAddOnMenuItems::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<GetAddOnMenuItemsRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    List<AddOnMenuItem> items = new List<AddOnMenuItem>();
                    if (FormatValue.NotEmptyValue(normalizedRequest.StatusState))
                    {
                        items = await SubscriptionOperation.GetAddOnMenuItemsByStatusAsync(normalizedRequest.StatusState, context);
                    }
                    else
                    {
                        items = await SubscriptionOperation.GetAddOnMenuItemsAsync(context);
                    }
                    return items;
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "GetAddOnMenuItems",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
